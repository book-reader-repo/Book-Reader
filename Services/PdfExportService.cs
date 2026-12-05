using iText.Html2pdf;
using iText.Html2pdf.Resolver.Font;
using iText.Kernel.Colors;
using iText.Kernel.Geom;
using iText.Kernel.Pdf;
using iText.Kernel.Pdf.Canvas;
using iText.Kernel.Utils;
using iText.Layout.Font;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Path = System.IO.Path;

namespace BookViewer.Services
{
    public class PdfExportService
    {
        private readonly BookService _bookService;

        public event EventHandler<int>? OnProgress;
        public event EventHandler<string>? OnComplete;
        public event EventHandler<string>? OnError;

        private string? _extractedFontPath;

        public PdfExportService(BookService bookService)
        {
            _bookService = bookService;
        }

        public async Task ExportBookAsPdfAsync(
            string outputPath,
            bool includeAnswers,
            bool includeTeacherNotes,
            bool includeStudentAnswers)
        {
            var tempDir = Path.Combine(Path.GetTempPath(), "BookViewerPdfExport");
        
            try
            {
                var totalPages = _bookService.PageFiles.Count;
                if (totalPages == 0)
                {
                    OnError?.Invoke(this, "No pages to export");
                    return;
                }
        
                if (Directory.Exists(tempDir))
                {
                    try { Directory.Delete(tempDir, true); } catch { }
                }
                Directory.CreateDirectory(tempDir);
        
                const float pxToPt = 0.75f;
                var pdfStreams = new List<byte[]>();
        
                for (int i = 0; i < totalPages; i++)
                {
                    OnProgress?.Invoke(this, (int)((i / (double)totalPages) * 100));
        
                    var filePath = _bookService.PageFiles[i];
        
                    string html = await _bookService.BuildPageHtmlForRenderAsync(
                        filePath, includeAnswers, includeTeacherNotes, includeStudentAnswers);
        
                    var (htmlWidthPx, htmlHeightPx) = ExtractPageDimensions(html);
                    var pageSize = new PageSize(htmlWidthPx * pxToPt, htmlHeightPx * pxToPt);
        
                    html = InjectPdfCss(html, htmlWidthPx, htmlHeightPx, pxToPt, includeTeacherNotes, includeStudentAnswers);
                    html = await ExtractBase64ImagesAsync(html, tempDir, i);
                    html = SanitizeUrisForAndroid(html);
        
                    var fontProvider = await BuildFontProviderAsync(html, tempDir);
                    var converterProperties = new ConverterProperties();
                    converterProperties.SetFontProvider(fontProvider);
                    converterProperties.SetCreateAcroForm(false);
        
                    var pageDir = Path.GetDirectoryName(filePath);
                    if (!string.IsNullOrWhiteSpace(pageDir) && Directory.Exists(pageDir))
                    {
                        var normalizedDir = pageDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                                            + Path.DirectorySeparatorChar;
                        converterProperties.SetBaseUri(new Uri(normalizedDir).AbsoluteUri);
                    }
        
                    byte[] pageBytes;
        
                    // 1. Generate the base HTML to PDF page
                    using (var ms = new MemoryStream())
                    {
                        using (var writer = new PdfWriter(ms))
                        using (var pdf = new PdfDocument(writer))
                        {
                            pdf.SetDefaultPageSize(pageSize);
                            HtmlConverter.ConvertToPdf(html, pdf, converterProperties);
                        }
                        pageBytes = ms.ToArray();
                    }
        
                    // 2. If answers requested, overlay the SVG shapes safely using AppendMode
                    if (includeAnswers)
                    {
                        var pageAnswers = ExtractAnswerPositions(html, pageSize.GetHeight(), pxToPt);
                        if (pageAnswers.Svgs.Count > 0)
                        {
                            using (var readMs = new MemoryStream(pageBytes))
                            using (var writeMs = new MemoryStream())
                            {
                                using (var reader = new PdfReader(readMs))
                                using (var writer = new PdfWriter(writeMs))
                                using (var pdf = new PdfDocument(reader, writer, new StampingProperties().UseAppendMode()))
                                {
                                    DrawSvgOverlays(pdf, pageAnswers.Svgs);
                                }
                                pageBytes = writeMs.ToArray();
                            }
                        }
                    }
        
                    pdfStreams.Add(pageBytes);
                }
        
                OnProgress?.Invoke(this, 100);
        
                using (var writer = new PdfWriter(outputPath))
                using (var mergedPdf = new PdfDocument(writer))
                {
                    var merger = new PdfMerger(mergedPdf);
                    foreach (var pdfBytes in pdfStreams)
                    {
                        using var ms = new MemoryStream(pdfBytes);
                        using var reader = new PdfReader(ms);
                        using var sourcePdf = new PdfDocument(reader);
                        merger.Merge(sourcePdf, 1, sourcePdf.GetNumberOfPages());
                    }
                }
        
                OnComplete?.Invoke(this, outputPath);
            }
            catch (Exception ex)
            {
                OnError?.Invoke(this, ex.Message);
            }
            finally
            {
                try
                {
                    if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
                }
                catch { }
            }
        }

        private (float widthPx, float heightPx) ExtractPageDimensions(string html)
        {
            float widthPx = 1024f;
            float heightPx = 1344f;

            var rezTagMatch = Regex.Match(html, @"<[^>]*\bid\s*=\s*[""']rez[""'][^>]*>", RegexOptions.IgnoreCase);
            if (rezTagMatch.Success)
            {
                string rezTag = rezTagMatch.Value;
                var wMatch = Regex.Match(rezTag, @"\bwidth\s*:\s*([\d\.]+)\s*(?:px)?", RegexOptions.IgnoreCase);
                var hMatch = Regex.Match(rezTag, @"\bheight\s*:\s*([\d\.]+)\s*(?:px)?", RegexOptions.IgnoreCase);

                if (wMatch.Success && TryParseFloat(wMatch.Groups[1].Value, out float w) && w > 0)
                    widthPx = w;
                if (hMatch.Success && TryParseFloat(hMatch.Groups[1].Value, out float h) && h > 0)
                    heightPx = h;
            }

            return (widthPx, heightPx);
        }

        private static string SanitizeUrisForAndroid(string html)
        {
            html = Regex.Replace(
                html,
                @"\bsrc\s*=\s*([""'])\s*\1",
                @"src=""about:blank""",
                RegexOptions.IgnoreCase);
        
            html = Regex.Replace(
                html,
                @"url\(\s*([""']?)\s*\1\s*\)",
                "none",
                RegexOptions.IgnoreCase);
        
            return html;
        }
        
        private class SvgOverlay
        {
            public string PathD { get; set; } = "";
            public float X { get; set; }
            public float Y { get; set; }
            public float W { get; set; }
            public float H { get; set; }
            public float ScaleX { get; set; } = 1.0f;
            public float ScaleY { get; set; } = 1.0f;
        }

        private class AnswerPositions
        {
            public List<SvgOverlay> Svgs { get; } = new();
        }

        private AnswerPositions ExtractAnswerPositions(string html, float pageHeight, float pxToPt)
        {
            var result = new AnswerPositions();
            var seen = new HashSet<string>(StringComparer.Ordinal);

            var svgRegex = new Regex(
                @"<svg\b(?<tag>[^>]*\bclass=[""'][^""']*\btbred\b[^""']*[""'][^>]*)>(?<content>[\s\S]*?)</svg>",
                RegexOptions.IgnoreCase);

            foreach (Match sm in svgRegex.Matches(html))
            {
                string tag = sm.Groups["tag"].Value;
                string content = sm.Groups["content"].Value;

                float leftPx = 0f, topPx = 0f, widthPx = 82f, heightPx = 32f;

                var leftMatch = Regex.Match(tag, @"(?:^|[;""'\s])left\s*:\s*(-?[\d\.]+)\s*(?:px)?", RegexOptions.IgnoreCase);
                var topMatch = Regex.Match(tag, @"(?:^|[;""'\s])top\s*:\s*(-?[\d\.]+)\s*(?:px)?", RegexOptions.IgnoreCase);
                var widthMatch = Regex.Match(tag, @"\bwidth\s*(?:=|:)\s*[""']?([\d\.]+)\s*(?:px)?", RegexOptions.IgnoreCase);
                var heightMatch = Regex.Match(tag, @"\bheight\s*(?:=|:)\s*[""']?([\d\.]+)\s*(?:px)?", RegexOptions.IgnoreCase);

                if (leftMatch.Success && TryParseFloat(leftMatch.Groups[1].Value, out float parsedLeft)) leftPx = parsedLeft;
                if (topMatch.Success && TryParseFloat(topMatch.Groups[1].Value, out float parsedTop)) topPx = parsedTop;
                if (widthMatch.Success && TryParseFloat(widthMatch.Groups[1].Value, out float parsedWidth) && parsedWidth > 0) widthPx = parsedWidth;
                if (heightMatch.Success && TryParseFloat(heightMatch.Groups[1].Value, out float parsedHeight) && parsedHeight > 0) heightPx = parsedHeight;

                var translateMatch = Regex.Match(tag, @"transform\s*:\s*translate\(\s*(-?[\d\.]+)(?:px)?(?:\s*,\s*(-?[\d\.]+)(?:px)?)?\s*\)", RegexOptions.IgnoreCase);
                if (translateMatch.Success)
                {
                    if (TryParseFloat(translateMatch.Groups[1].Value, out float tx)) leftPx += tx;
                    if (translateMatch.Groups[2].Success && TryParseFloat(translateMatch.Groups[2].Value, out float ty)) topPx += ty;
                }

                float x = leftPx * pxToPt;
                float y = pageHeight - ((topPx + heightPx) * pxToPt);
                float w = widthPx * pxToPt;
                float h = heightPx * pxToPt;

                float vbWidth = widthPx;
                float vbHeight = heightPx;

                var viewBoxMatch = Regex.Match(tag, @"\bviewBox=[""']\s*(-?[\d\.]+)[,\s]+(-?[\d\.]+)[,\s]+([\d\.]+)[,\s]+([\d\.]+)\s*[""']", RegexOptions.IgnoreCase);
                if (viewBoxMatch.Success &&
                    TryParseFloat(viewBoxMatch.Groups[3].Value, out float parsedVbW) && parsedVbW > 0 &&
                    TryParseFloat(viewBoxMatch.Groups[4].Value, out float parsedVbH) && parsedVbH > 0)
                {
                    vbWidth = parsedVbW;
                    vbHeight = parsedVbH;
                }

                float scaleX = w / vbWidth;
                float scaleY = h / vbHeight;

                foreach (var d in ExtractAllShapePaths(content))
                {
                    string key = $"{leftPx:0.##}|{topPx:0.##}|{widthPx:0.##}|{heightPx:0.##}|{d}";
                    if (!seen.Add(key)) continue;

                    result.Svgs.Add(new SvgOverlay
                    {
                        PathD = d,
                        X = x,
                        Y = y,
                        W = w,
                        H = h,
                        ScaleX = scaleX,
                        ScaleY = scaleY
                    });
                }
            }

            return result;
        }

        private static IEnumerable<string> ExtractAllShapePaths(string svgContent)
        {
            foreach (Match m in Regex.Matches(svgContent, @"<path\b[^>]*\bd=[""']([^""']+)[""']", RegexOptions.IgnoreCase))
                yield return m.Groups[1].Value;

            foreach (Match m in Regex.Matches(svgContent, @"<line\b([^>]*)/?>", RegexOptions.IgnoreCase))
            {
                var attrs = m.Groups[1].Value;
                if (TryGetAttr(attrs, "x1", out float x1) && TryGetAttr(attrs, "y1", out float y1) &&
                    TryGetAttr(attrs, "x2", out float x2) && TryGetAttr(attrs, "y2", out float y2))
                {
                    yield return $"M {F(x1)} {F(y1)} L {F(x2)} {F(y2)}";
                }
            }

            foreach (Match m in Regex.Matches(svgContent, @"<circle\b([^>]*)/?>", RegexOptions.IgnoreCase))
            {
                var attrs = m.Groups[1].Value;
                TryGetAttr(attrs, "cx", out float cx);
                TryGetAttr(attrs, "cy", out float cy);
                if (TryGetAttr(attrs, "r", out float r) && r > 0)
                    yield return EllipseToPath(cx, cy, r, r);
            }

            foreach (Match m in Regex.Matches(svgContent, @"<ellipse\b([^>]*)/?>", RegexOptions.IgnoreCase))
            {
                var attrs = m.Groups[1].Value;
                TryGetAttr(attrs, "cx", out float cx);
                TryGetAttr(attrs, "cy", out float cy);
                if (TryGetAttr(attrs, "rx", out float rx) && TryGetAttr(attrs, "ry", out float ry) && rx > 0 && ry > 0)
                    yield return EllipseToPath(cx, cy, rx, ry);
            }

            foreach (Match m in Regex.Matches(svgContent, @"<rect\b([^>]*)/?>", RegexOptions.IgnoreCase))
            {
                var attrs = m.Groups[1].Value;
                TryGetAttr(attrs, "x", out float rx);
                TryGetAttr(attrs, "y", out float ry);
                if (TryGetAttr(attrs, "width", out float rw) && TryGetAttr(attrs, "height", out float rh))
                    yield return $"M {F(rx)} {F(ry)} L {F(rx + rw)} {F(ry)} L {F(rx + rw)} {F(ry + rh)} L {F(rx)} {F(ry + rh)} Z";
            }

            foreach (Match m in Regex.Matches(svgContent, @"<(polygon|polyline)\b([^>]*)/?>", RegexOptions.IgnoreCase))
            {
                bool closed = m.Groups[1].Value.Equals("polygon", StringComparison.OrdinalIgnoreCase);
                var ptsMatch = Regex.Match(m.Groups[2].Value, @"\bpoints=[""']([^""']+)[""']", RegexOptions.IgnoreCase);
                if (!ptsMatch.Success) continue;

                var nums = Regex.Matches(ptsMatch.Groups[1].Value, @"-?\d*\.?\d+");
                if (nums.Count < 4) continue;

                var sb = new StringBuilder();
                for (int i = 0; i + 1 < nums.Count; i += 2)
                {
                    sb.Append(i == 0 ? "M " : "L ");
                    sb.Append(nums[i].Value).Append(' ').Append(nums[i + 1].Value).Append(' ');
                }
                if (closed) sb.Append('Z');
                yield return sb.ToString();
            }
        }

        private static string EllipseToPath(float cx, float cy, float rx, float ry)
        {
            const float k = 0.55228475f;
            float ox = rx * k, oy = ry * k;
            return $"M {F(cx - rx)} {F(cy)} " +
                   $"C {F(cx - rx)} {F(cy - oy)}, {F(cx - ox)} {F(cy - ry)}, {F(cx)} {F(cy - ry)} " +
                   $"C {F(cx + ox)} {F(cy - ry)}, {F(cx + rx)} {F(cy - oy)}, {F(cx + rx)} {F(cy)} " +
                   $"C {F(cx + rx)} {F(cy + oy)}, {F(cx + ox)} {F(cy + ry)}, {F(cx)} {F(cy + ry)} " +
                   $"C {F(cx - ox)} {F(cy + ry)}, {F(cx - rx)} {F(cy + oy)}, {F(cx - rx)} {F(cy)} Z";
        }

        private static bool TryGetAttr(string attrs, string name, out float value)
        {
            value = 0f;
            var match = Regex.Match(attrs, $@"\b{Regex.Escape(name)}=[""'](-?[\d\.]+)[""']", RegexOptions.IgnoreCase);
            return match.Success && float.TryParse(match.Groups[1].Value, NumberStyles.Any, CultureInfo.InvariantCulture, out value);
        }

        private static string F(float v) => v.ToString("0.###", CultureInfo.InvariantCulture);

        private void DrawSvgOverlays(PdfDocument pdf, List<SvgOverlay> svgs)
        {
            if (pdf.GetNumberOfPages() == 0 || svgs.Count == 0) return;
            var pdfPage = pdf.GetPage(1);
            var bookRed = new DeviceRgb(228, 4, 119);

            var canvas = new PdfCanvas(pdfPage.NewContentStreamAfter(), pdfPage.GetResources(), pdf);
            canvas.SetStrokeColor(bookRed);
            canvas.SetLineWidth(1.0f);

            foreach (var shape in svgs)
            {
                DrawSvgPath(canvas, shape);
                canvas.Stroke();
            }

            canvas.Release();
        }

        private void DrawSvgPath(PdfCanvas canvas, SvgOverlay shape)
        {
            try
            {
                var matches = Regex.Matches(shape.PathD, @"([a-zA-Z])|([+-]?(?:\d+\.?\d*|\.\d+)(?:[eE][+-]?\d+)?)");
                float currentX = 0f, currentY = 0f;
                float startX = 0f, startY = 0f;
                float? lastCubicCtrlX = null, lastCubicCtrlY = null;
                float? lastQuadCtrlX = null, lastQuadCtrlY = null;
                bool startNewSubpath = true;

                float ToPdfX(float svgX) => shape.X + svgX * shape.ScaleX;
                float ToPdfY(float svgY) => shape.Y + shape.H - (svgY * shape.ScaleY);

                int i = 0;
                char currentCmd = '\0';

                while (i < matches.Count)
                {
                    string token = matches[i].Value;
                    if (token.Length == 1 && char.IsLetter(token[0]))
                    {
                        currentCmd = token[0];
                        i++;
                        if (char.ToUpperInvariant(currentCmd) == 'Z')
                        {
                            canvas.ClosePath();
                            currentX = startX;
                            currentY = startY;
                            startNewSubpath = true;
                            lastCubicCtrlX = lastCubicCtrlY = lastQuadCtrlX = lastQuadCtrlY = null;
                            currentCmd = '\0';
                        }
                        continue;
                    }

                    if (currentCmd == '\0')
                    {
                        i++;
                        continue;
                    }

                    bool isRel = char.IsLower(currentCmd);
                    char upper = char.ToUpperInvariant(currentCmd);

                    if (upper == 'H')
                    {
                        if (!TryParseFloat(matches[i++].Value, out float x)) break;
                        currentX = isRel ? currentX + x : x;
                        canvas.LineTo(ToPdfX(currentX), ToPdfY(currentY));
                        lastCubicCtrlX = lastCubicCtrlY = lastQuadCtrlX = lastQuadCtrlY = null;
                    }
                    else if (upper == 'V')
                    {
                        if (!TryParseFloat(matches[i++].Value, out float y)) break;
                        currentY = isRel ? currentY + y : y;
                        canvas.LineTo(ToPdfX(currentX), ToPdfY(currentY));
                        lastCubicCtrlX = lastCubicCtrlY = lastQuadCtrlX = lastQuadCtrlY = null;
                    }
                    else if (upper == 'M' || upper == 'L' || upper == 'T')
                    {
                        if (i + 1 >= matches.Count ||
                            !TryParseFloat(matches[i++].Value, out float p1) ||
                            !TryParseFloat(matches[i++].Value, out float p2)) break;

                        float nx = isRel ? currentX + p1 : p1;
                        float ny = isRel ? currentY + p2 : p2;

                        if (upper == 'M')
                        {
                            if (startNewSubpath) { startX = nx; startY = ny; startNewSubpath = false; }
                            canvas.MoveTo(ToPdfX(nx), ToPdfY(ny));
                            currentX = nx;
                            currentY = ny;
                            currentCmd = isRel ? 'l' : 'L';
                            lastCubicCtrlX = lastCubicCtrlY = lastQuadCtrlX = lastQuadCtrlY = null;
                        }
                        else if (upper == 'L')
                        {
                            canvas.LineTo(ToPdfX(nx), ToPdfY(ny));
                            currentX = nx;
                            currentY = ny;
                            lastCubicCtrlX = lastCubicCtrlY = lastQuadCtrlX = lastQuadCtrlY = null;
                        }
                        else
                        {
                            float cx = lastQuadCtrlX.HasValue ? 2 * currentX - lastQuadCtrlX.Value : currentX;
                            float cy = lastQuadCtrlY.HasValue ? 2 * currentY - lastQuadCtrlY.Value : currentY;
                            float q1x = currentX + 2f / 3f * (cx - currentX);
                            float q1y = currentY + 2f / 3f * (cy - currentY);
                            float q2x = nx + 2f / 3f * (cx - nx);
                            float q2y = ny + 2f / 3f * (cy - ny);
                            canvas.CurveTo(ToPdfX(q1x), ToPdfY(q1y), ToPdfX(q2x), ToPdfY(q2y), ToPdfX(nx), ToPdfY(ny));
                            lastQuadCtrlX = cx;
                            lastQuadCtrlY = cy;
                            currentX = nx;
                            currentY = ny;
                        }
                    }
                    else if (upper == 'S' || upper == 'Q')
                    {
                        if (i + 3 >= matches.Count ||
                            !TryParseFloat(matches[i++].Value, out float p1) ||
                            !TryParseFloat(matches[i++].Value, out float p2) ||
                            !TryParseFloat(matches[i++].Value, out float p3) ||
                            !TryParseFloat(matches[i++].Value, out float p4)) break;

                        float ex = isRel ? currentX + p3 : p3;
                        float ey = isRel ? currentY + p4 : p4;

                        if (upper == 'S')
                        {
                            float x1 = lastCubicCtrlX.HasValue ? 2 * currentX - lastCubicCtrlX.Value : currentX;
                            float y1 = lastCubicCtrlY.HasValue ? 2 * currentY - lastCubicCtrlY.Value : currentY;
                            float x2 = isRel ? currentX + p1 : p1;
                            float y2 = isRel ? currentY + p2 : p2;
                            canvas.CurveTo(ToPdfX(x1), ToPdfY(y1), ToPdfX(x2), ToPdfY(y2), ToPdfX(ex), ToPdfY(ey));
                            lastCubicCtrlX = x2;
                            lastCubicCtrlY = y2;
                            currentX = ex;
                            currentY = ey;
                        }
                        else
                        {
                            float cx = isRel ? currentX + p1 : p1;
                            float cy = isRel ? currentY + p2 : p2;
                            float q1x = currentX + 2f / 3f * (cx - currentX);
                            float q1y = currentY + 2f / 3f * (cy - currentY);
                            float q2x = ex + 2f / 3f * (cx - ex);
                            float q2y = ey + 2f / 3f * (cy - ey);
                            canvas.CurveTo(ToPdfX(q1x), ToPdfY(q1y), ToPdfX(q2x), ToPdfY(q2y), ToPdfX(ex), ToPdfY(ey));
                            lastQuadCtrlX = cx;
                            lastQuadCtrlY = cy;
                            currentX = ex;
                            currentY = ey;
                        }
                    }
                    else if (upper == 'C')
                    {
                        if (i + 5 >= matches.Count ||
                            !TryParseFloat(matches[i++].Value, out float p1) ||
                            !TryParseFloat(matches[i++].Value, out float p2) ||
                            !TryParseFloat(matches[i++].Value, out float p3) ||
                            !TryParseFloat(matches[i++].Value, out float p4) ||
                            !TryParseFloat(matches[i++].Value, out float p5) ||
                            !TryParseFloat(matches[i++].Value, out float p6)) break;

                        float x1 = isRel ? currentX + p1 : p1;
                        float y1 = isRel ? currentY + p2 : p2;
                        float x2 = isRel ? currentX + p3 : p3;
                        float y2 = isRel ? currentY + p4 : p4;
                        float x3 = isRel ? currentX + p5 : p5;
                        float y3 = isRel ? currentY + p6 : p6;

                        canvas.CurveTo(ToPdfX(x1), ToPdfY(y1), ToPdfX(x2), ToPdfY(y2), ToPdfX(x3), ToPdfY(y3));
                        lastCubicCtrlX = x2;
                        lastCubicCtrlY = y2;
                        currentX = x3;
                        currentY = y3;
                    }
                    else if (upper == 'A')
                    {
                        if (i + 6 >= matches.Count ||
                            !TryParseFloat(matches[i++].Value, out float rx) ||
                            !TryParseFloat(matches[i++].Value, out float ry) ||
                            !TryParseFloat(matches[i++].Value, out float xRotDeg) ||
                            !TryParseFloat(matches[i++].Value, out float largeArcFlag) ||
                            !TryParseFloat(matches[i++].Value, out float sweepFlag) ||
                            !TryParseFloat(matches[i++].Value, out float x) ||
                            !TryParseFloat(matches[i++].Value, out float y)) break;

                        float ex = isRel ? currentX + x : x;
                        float ey = isRel ? currentY + y : y;

                        foreach (var (c1x, c1y, c2x, c2y, px, py) in ArcToCubics(
                            currentX, currentY, rx, ry, xRotDeg, largeArcFlag != 0f, sweepFlag != 0f, ex, ey))
                        {
                            canvas.CurveTo(ToPdfX(c1x), ToPdfY(c1y), ToPdfX(c2x), ToPdfY(c2y), ToPdfX(px), ToPdfY(py));
                        }

                        currentX = ex;
                        currentY = ey;
                        lastCubicCtrlX = lastCubicCtrlY = lastQuadCtrlX = lastQuadCtrlY = null;
                    }
                    else
                    {
                        i++;
                    }
                }
            }
            catch { }
        }

        private static IEnumerable<(float c1x, float c1y, float c2x, float c2y, float x, float y)> ArcToCubics(
            float x1, float y1, float rx, float ry, float phiDeg, bool largeArc, bool sweep, float x2, float y2)
        {
            if (Math.Abs(x1 - x2) < 1e-5f && Math.Abs(y1 - y2) < 1e-5f) yield break;
            rx = Math.Abs(rx);
            ry = Math.Abs(ry);
            if (rx < 1e-5f || ry < 1e-5f)
            {
                yield return (x1, y1, x2, y2, x2, y2);
                yield break;
            }

            double phi = phiDeg * Math.PI / 180.0;
            double cosPhi = Math.Cos(phi), sinPhi = Math.Sin(phi);

            double dx2 = (x1 - x2) / 2.0, dy2 = (y1 - y2) / 2.0;
            double x1p = cosPhi * dx2 + sinPhi * dy2;
            double y1p = -sinPhi * dx2 + cosPhi * dy2;

            double rxSq = rx * rx, rySq = ry * ry;
            double x1pSq = x1p * x1p, y1pSq = y1p * y1p;
            double lambda = x1pSq / rxSq + y1pSq / rySq;
            if (lambda > 1.0)
            {
                double s = Math.Sqrt(lambda);
                rx *= (float)s;
                ry *= (float)s;
                rxSq = rx * rx;
                rySq = ry * ry;
            }

            double num = Math.Max(0.0, rxSq * rySq - rxSq * y1pSq - rySq * x1pSq);
            double den = rxSq * y1pSq + rySq * x1pSq;
            double factor = Math.Sqrt(num / den) * (largeArc == sweep ? -1.0 : 1.0);

            double cxp = factor * (rx * y1p / ry);
            double cyp = factor * (-ry * x1p / rx);

            double cx = cosPhi * cxp - sinPhi * cyp + (x1 + x2) / 2.0;
            double cy = sinPhi * cxp + cosPhi * cyp + (y1 + y2) / 2.0;

            static double Angle(double ux, double uy, double vx, double vy)
            {
                double dot = ux * vx + uy * vy;
                double len = Math.Sqrt((ux * ux + uy * uy) * (vx * vx + vy * vy));
                double cos = Math.Clamp(dot / Math.Max(len, 1e-9), -1.0, 1.0);
                double ang = Math.Acos(cos);
                return (ux * vy - uy * vx < 0) ? -ang : ang;
            }

            double ux = (x1p - cxp) / rx, uy = (y1p - cyp) / ry;
            double vx = (-x1p - cxp) / rx, vy = (-y1p - cyp) / ry;

            double theta1 = Angle(1.0, 0.0, ux, uy);
            double deltaTheta = Angle(ux, uy, vx, vy);

            if (!sweep && deltaTheta > 0) deltaTheta -= 2.0 * Math.PI;
            if (sweep && deltaTheta < 0) deltaTheta += 2.0 * Math.PI;

            int segments = Math.Max(1, (int)Math.Ceiling(Math.Abs(deltaTheta) / (Math.PI / 2.0)));
            double step = deltaTheta / segments;

            double curAngle = theta1;
            for (int s = 0; s < segments; s++)
            {
                double nextAngle = curAngle + step;
                double alpha = 4.0 / 3.0 * Math.Tan((nextAngle - curAngle) / 4.0);

                double sin1 = Math.Sin(curAngle), cos1 = Math.Cos(curAngle);
                double sin2 = Math.Sin(nextAngle), cos2 = Math.Cos(nextAngle);

                double p1x = cos1 - alpha * sin1;
                double p1y = sin1 + alpha * cos1;
                double p2x = cos2 + alpha * sin2;
                double p2y = sin2 - alpha * cos2;

                double MapX(double ex, double ey) => cx + cosPhi * rx * ex - sinPhi * ry * ey;
                double MapY(double ex, double ey) => cy + sinPhi * rx * ex + cosPhi * ry * ey;

                yield return (
                    (float)MapX(p1x, p1y),
                    (float)MapY(p1x, p1y),
                    (float)MapX(p2x, p2y),
                    (float)MapY(p2x, p2y),
                    (float)MapX(cos2, sin2),
                    (float)MapY(cos2, sin2)
                );

                curAngle = nextAngle;
            }
        }

        private bool TryParseFloat(string s, out float result)
        {
            return float.TryParse(s, NumberStyles.Any, CultureInfo.InvariantCulture, out result);
        }

        private async Task<FontProvider> BuildFontProviderAsync(string html, string tempDir)
        {
            var provider = new DefaultFontProvider(false, false, false);
            bool anyRegistered = false;

            foreach (Match fontFace in Regex.Matches(html, @"@font-face\s*\{[^}]*\}", RegexOptions.IgnoreCase))
            {
                var base64Match = Regex.Match(fontFace.Value, @"base64,([^""']+)\)", RegexOptions.IgnoreCase);
                if (!base64Match.Success) continue;

                try
                {
                    var fontBytes = Convert.FromBase64String(base64Match.Groups[1].Value);

                    if (_extractedFontPath == null || !File.Exists(_extractedFontPath))
                    {
                        _extractedFontPath = Path.Combine(tempDir, "book_font.ttf");
                        await File.WriteAllBytesAsync(_extractedFontPath, fontBytes);
                    }

                    provider.AddFont(_extractedFontPath);
                    anyRegistered = true;
                }
                catch { }

                if (anyRegistered) break;
            }

            if (!anyRegistered)
            {
                provider = new DefaultFontProvider(true, true, true);
            }

            return provider;
        }

        private string InjectPdfCss(
            string html,
            float widthPx,
            float heightPx,
            float pxToPt,
            bool includeTeacherNotes,
            bool includeStudentAnswers)
        {
            string widthPt = (widthPx * pxToPt).ToString("0.###", CultureInfo.InvariantCulture);
            string heightPt = (heightPx * pxToPt).ToString("0.###", CultureInfo.InvariantCulture);

            var css = $@"
<style>
    @page {{ size: {widthPt}pt {heightPt}pt; margin: 0 !important; }}
    html, body {{ margin: 0 !important; padding: 0 !important; width: {widthPt}pt !important; height: {heightPt}pt !important; overflow: visible !important; background: #fff !important; }}
    .page-container {{ position: relative !important; width: {widthPt}pt !important; height: {heightPt}pt !important; transform: scale(1) !important; transform-origin: top left !important; margin: 0 !important; }}
    img {{ max-width: 100% !important; height: auto !important; }}

    /* HIDE INTERACTIVE BUTTONS AND SVGS FROM PDFHTML */
    .hideBtn, img.hideBtn, img.redbtn, img.hsgbtn, img.has2btn, svg.tbred {{ display: none !important; visibility: hidden !important; }}
";

            if (includeStudentAnswers || includeTeacherNotes)
            {
                css += @"
    pane.redAnswer { display: block !important; visibility: visible !important; }
";
            }

            if (includeStudentAnswers)
            {
                css += @"
    div.tbred { display: block !important; visibility: visible !important; color: #E40477 !important; }
";
            }

            if (includeTeacherNotes)
            {
                css += @"
    div.tbnote { display: block !important; visibility: visible !important; color: #E40477 !important; }
";
            }

            css += "</style>";

            if (html.Contains("<head>"))
                return html.Replace("<head>", "<head>" + css);
            return css + html;
        }

        private async Task<string> ExtractBase64ImagesAsync(string html, string tempDir, int pageIndex)
        {
            var matches = Regex.Matches(html,
                @"src=""(data:image/([^;]+);base64,([^""]+))""",
                RegexOptions.IgnoreCase);

            foreach (Match match in matches)
            {
                var dataUri = match.Groups[1].Value;
                var ext = match.Groups[2].Value;
                var base64 = match.Groups[3].Value;

                var fileName = $"img_{pageIndex}_{Guid.NewGuid():N}.{ext}";
                var filePath = Path.Combine(tempDir, fileName);

                try
                {
                    await File.WriteAllBytesAsync(filePath, Convert.FromBase64String(base64));
                    var fileUri = new Uri(filePath).AbsoluteUri;
                    html = html.Replace(dataUri, fileUri);
                }
                catch { }
            }
            return html;
        }
    }
}
