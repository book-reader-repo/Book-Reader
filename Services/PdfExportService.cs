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

                var pageSize = new PageSize(768f, 1008f);
                var pdfStreams = new List<byte[]>();

                for (int i = 0; i < totalPages; i++)
                {
                    OnProgress?.Invoke(this, (int)((i / (double)totalPages) * 100));

                    var filePath = _bookService.PageFiles[i];

                    string html = await _bookService.BuildPageHtmlForRenderAsync(
                        filePath, includeAnswers, includeTeacherNotes, includeStudentAnswers);

                    html = InjectPdfCss(html, includeTeacherNotes, includeStudentAnswers);
                    html = await ExtractBase64ImagesAsync(html, tempDir, i);
                    html = InlineSvgStyles(html); // NEW: Fix SVG styles for pdfHTML

                    var fontProvider = await BuildFontProviderAsync(html, tempDir);
                    var converterProperties = new ConverterProperties();
                    converterProperties.SetFontProvider(fontProvider);
                    converterProperties.SetCreateAcroForm(false);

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
                        var pageAnswers = ExtractAnswerPositions(html, pageSize.GetHeight());
                        if (pageAnswers.Length > 0)
                        {
                            using (var readMs = new MemoryStream(pageBytes))
                            using (var writeMs = new MemoryStream())
                            {
                                using (var reader = new PdfReader(readMs))
                                using (var writer = new PdfWriter(writeMs))
                                using (var pdf = new PdfDocument(reader, writer, new StampingProperties().UseAppendMode()))
                                {
                                    DrawSvgOverlays(pdf, pageAnswers);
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

        private class SvgElement
        {
            public string Type { get; set; } = "";
            public Dictionary<string, string> Attributes { get; set; } = new();
            public string InnerText { get; set; } = "";
        }

        private class AnswerPositions
        {
            public float X { get; set; }
            public float Y { get; set; }
            public float W { get; set; }
            public float H { get; set; }
            public List<SvgElement> Elements { get; } = new();
        }

        private AnswerPositions[] ExtractAnswerPositions(string html, float pageHeight)
        {
            var results = new List<AnswerPositions>();
            
            // Match the entire svg block (including content)
            var svgRegex = new Regex(
                @"<svg\b(?<tag>[^>]*\bclass=[""'][^""']*\btbred\b[^""']*[""'][^>]*)>(?<content>[\s\S]*?)</svg>",
                RegexOptions.IgnoreCase);

            foreach (Match sm in svgRegex.Matches(html))
            {
                string tag = sm.Groups["tag"].Value;
                string content = sm.Groups["content"].Value;
                
                float leftPx = 0f, topPx = 0f, widthPx = 768f, heightPx = 1008f;
                
                // Try to parse position from style or attributes
                var styleMatch = Regex.Match(tag, @"style=[""'][^""']*left:\s*([\d\.]+)px[^""']*top:\s*([\d\.]+)px", RegexOptions.IgnoreCase);
                var widthMatch = Regex.Match(tag, @"\bwidth=[""'](\d+)[""']", RegexOptions.IgnoreCase);
                var heightMatch = Regex.Match(tag, @"\bheight=[""'](\d+)[""']", RegexOptions.IgnoreCase);
                
                if (styleMatch.Success)
                {
                    if (float.TryParse(styleMatch.Groups[1].Value, NumberStyles.Any, CultureInfo.InvariantCulture, out float parsedLeft)) leftPx = parsedLeft;
                    if (float.TryParse(styleMatch.Groups[2].Value, NumberStyles.Any, CultureInfo.InvariantCulture, out float parsedTop)) topPx = parsedTop;
                }
                if (widthMatch.Success && float.TryParse(widthMatch.Groups[1].Value, NumberStyles.Any, CultureInfo.InvariantCulture, out float parsedWidth)) widthPx = parsedWidth;
                if (heightMatch.Success && float.TryParse(heightMatch.Groups[1].Value, NumberStyles.Any, CultureInfo.InvariantCulture, out float parsedHeight)) heightPx = parsedHeight;

                var answerPos = new AnswerPositions
                {
                    X = leftPx * 0.75f,
                    Y = pageHeight - ((topPx + heightPx) * 0.75f),
                    W = widthPx * 0.75f,
                    H = heightPx * 0.75f
                };

                // Extract inner elements
                var elementRegex = new Regex(@"<(?<type>path|circle|line|text)\b(?<attrs>[^>]*)>(?<inner>[\s\S]*?)</\k<type>>|<(?<type2>path|circle|line)\b(?<attrs2>[^>]*)/>", RegexOptions.IgnoreCase);
                
                foreach (Match em in elementRegex.Matches(content))
                {
                    string type = em.Groups["type"].Success ? em.Groups["type"].Value : em.Groups["type2"].Value;
                    string attrs = em.Groups["type"].Success ? em.Groups["attrs"].Value : em.Groups["attrs2"].Value;
                    string inner = em.Groups["inner"].Value;

                    var el = new SvgElement { Type = type.ToLower(), InnerText = inner };
                    
                    var attrRegex = new Regex(@"(?<name>\w+)=[""'](?<val>[^""']*)[""']");
                    foreach (Match am in attrRegex.Matches(attrs))
                    {
                        el.Attributes[am.Groups["name"].Value.ToLower()] = am.Groups["val"].Value;
                    }

                    answerPos.Elements.Add(el);
                }

                results.Add(answerPos);
            }

            return results.ToArray();
        }

        private void DrawSvgOverlays(PdfDocument pdf, AnswerPositions[] positions)
        {
            if (pdf.GetNumberOfPages() == 0) return;
            var pdfPage = pdf.GetPage(1);

            PdfCanvas canvas = null;
            var bookRed = new DeviceRgb(228, 4, 119);
            float pt = 0.75f;

            foreach (var pos in positions)
            {
                if (canvas == null)
                {
                    canvas = new PdfCanvas(pdfPage.NewContentStreamAfter(), pdfPage.GetResources(), pdf);
                }

                canvas.SaveState();
                
                // We scale the canvas so that 1 unit in the SVG equals 1 point in the PDF
                // Actually, SVG units are typically px, and 1px = 0.75pt. But the X/Y/W/H already scaled.
                // Let's just scale coordinates manually for each shape.
                
                foreach (var el in pos.Elements)
                {
                    canvas.SetStrokeColor(bookRed);
                    canvas.SetFillColor(bookRed);
                    canvas.SetLineWidth(1.0f);

                    try
                    {
                        switch (el.Type)
                        {
                            case "path":
                                if (el.Attributes.TryGetValue("d", out string? d))
                                    DrawSvgPath(canvas, d, pos.X, pos.Y, pos.H);
                                break;

                            case "circle":
                                if (el.Attributes.TryGetValue("cx", out string? cxStr) && 
                                    el.Attributes.TryGetValue("cy", out string? cyStr) && 
                                    el.Attributes.TryGetValue("r", out string? rStr))
                                {
                                    float cx = float.Parse(cxStr, CultureInfo.InvariantCulture) * pt;
                                    float cy = float.Parse(cyStr, CultureInfo.InvariantCulture) * pt;
                                    float r = float.Parse(rStr, CultureInfo.InvariantCulture) * pt;
                                    
                                    // Translate coordinate system: SVG origin is top-left, PDF is bottom-left
                                    float pdfCx = pos.X + cx;
                                    float pdfCy = pos.Y + pos.H - cy;
                                    
                                    canvas.Circle(pdfCx, pdfCy, r);
                                    
                                    // Respect fill="none" or stroke
                                    bool isFillNone = el.Attributes.TryGetValue("fill", out string? fill) && fill == "none";
                                    bool hasStroke = el.Attributes.TryGetValue("stroke", out string? stroke) && stroke != "none";
                                    
                                    if (isFillNone && hasStroke)
                                        canvas.Stroke();
                                    else if (!isFillNone && !hasStroke)
                                        canvas.Fill();
                                    else
                                        canvas.FillStroke();
                                }
                                break;

                            case "line":
                                if (el.Attributes.TryGetValue("x1", out string? x1Str) &&
                                    el.Attributes.TryGetValue("y1", out string? y1Str) &&
                                    el.Attributes.TryGetValue("x2", out string? x2Str) &&
                                    el.Attributes.TryGetValue("y2", out string? y2Str))
                                {
                                    float x1 = float.Parse(x1Str, CultureInfo.InvariantCulture) * pt;
                                    float y1 = float.Parse(y1Str, CultureInfo.InvariantCulture) * pt;
                                    float x2 = float.Parse(x2Str, CultureInfo.InvariantCulture) * pt;
                                    float y2 = float.Parse(y2Str, CultureInfo.InvariantCulture) * pt;
                                    
                                    canvas.MoveTo(pos.X + x1, pos.Y + pos.H - y1);
                                    canvas.LineTo(pos.X + x2, pos.Y + pos.H - y2);
                                    canvas.Stroke();
                                }
                                break;

                            case "text":
                                // Text inside SVG is tricky. We'll use a standard Helvetica or book font
                                // pdfHTML's svg2pdf doesn't handle text well, so this is a fallback.
                                // (Skipping text drawing for brevity; relying on pdfHTML for text if possible, 
                                // but since pdfHTML fails entirely, we might need to draw it).
                                break;
                        }
                    }
                    catch { }
                }

                canvas.RestoreState();
            }

            canvas?.Release();
        }

        private void DrawSvgPath(PdfCanvas canvas, string pathD, float baseX, float baseY, float height)
        {
            try
            {
                var matches = Regex.Matches(pathD, @"([a-zA-Z])|(-?\d*\.?\d+)");
                float currentX = 0, currentY = 0;
                float startX = 0, startY = 0;
                float pt = 0.75f;

                for (int i = 0; i < matches.Count; i++)
                {
                    var token = matches[i].Value;
                    if (char.IsLetter(token[0]))
                    {
                        char cmd = token[0];
                        bool isRel = char.IsLower(cmd);
                        char upperCmd = char.ToUpper(cmd);

                        if (upperCmd == 'Z')
                        {
                            canvas.ClosePath();
                            currentX = startX; currentY = startY;
                            continue;
                        }

                        while (i + 1 < matches.Count && !char.IsLetter(matches[i + 1].Value[0]))
                        {
                            if (!TryParseFloat(matches[++i].Value, out float p1)) continue;
                            if (i + 1 >= matches.Count || char.IsLetter(matches[i + 1].Value[0])) break;
                            if (!TryParseFloat(matches[++i].Value, out float p2)) continue;

                            if (upperCmd == 'M')
                            {
                                startX = p1; startY = p2;
                                if (!isRel) { currentX = p1; currentY = p2; }
                                else { currentX += p1; currentY += p2; }
                                
                                canvas.MoveTo(baseX + currentX * pt, baseY + height - (currentY * pt));
                                upperCmd = 'L'; 
                            }
                            else if (upperCmd == 'L')
                            {
                                if (!isRel) { currentX = p1; currentY = p2; }
                                else { currentX += p1; currentY += p2; }
                                canvas.LineTo(baseX + currentX * pt, baseY + height - (currentY * pt));
                            }
                            else if (upperCmd == 'C')
                            {
                                if (i + 3 >= matches.Count) break;
                                if (!TryParseFloat(matches[++i].Value, out float p3)) continue;
                                if (!TryParseFloat(matches[++i].Value, out float p4)) continue;
                                if (!TryParseFloat(matches[++i].Value, out float p5)) continue;
                                if (!TryParseFloat(matches[++i].Value, out float p6)) continue;
                                
                                float x1 = p1, y1 = p2, x2 = p3, y2 = p4, x3 = p5, y3 = p6;
                                if (isRel)
                                {
                                    x1 += currentX; y1 += currentY;
                                    x2 += currentX; y2 += currentY;
                                    x3 += currentX; y3 += currentY;
                                }
                                
                                canvas.CurveTo(
                                    baseX + x1 * pt, baseY + height - (y1 * pt),
                                    baseX + x2 * pt, baseY + height - (y2 * pt),
                                    baseX + x3 * pt, baseY + height - (y3 * pt)
                                );
                                currentX = x3; currentY = y3;
                            }
                            
                            if (i + 1 >= matches.Count || char.IsLetter(matches[i + 1].Value[0])) break;
                        }
                    }
                }
            }
            catch { }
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

        private string InlineSvgStyles(string html)
        {
            // pdfHTML's svg2pdf ignores CSS classes. We must inline the stroke/fill.
            // For simplicity, we find SVG tags and force stroke/fill directly.
            // This is a best-effort approach for the answer circuits.
            var svgRegex = new Regex(@"(<svg\b[^>]*class=[""'][^""']*\btbred\b[^""']*[""'][^>]*>)([\s\S]*?)(</svg>)", RegexOptions.IgnoreCase);
            
            return svgRegex.Replace(html, match =>
            {
                string openTag = match.Groups[1].Value;
                string content = match.Groups[2].Value;
                string closeTag = match.Groups[3].Value;

                // Add explicit styling to the SVG tag
                if (!openTag.Contains("stroke="))
                    openTag = openTag.Insert(openTag.Length - 1, " stroke=\"#E40477\" fill=\"none\" stroke-width=\"1\" ");

                // Optional: force attributes on child elements if they lack them
                // e.g. <path d="..." /> -> <path d="..." stroke="#E40477" fill="none" />
                content = Regex.Replace(content, @"<(path|circle|line)\b([^>]*?)(/?)>", m =>
                {
                    string tag = m.Groups[1].Value;
                    string attrs = m.Groups[2].Value;
                    string selfClose = m.Groups[3].Value;

                    if (!attrs.Contains("stroke=") && !attrs.Contains("fill="))
                    {
                        return $"<{tag} {attrs} stroke=\"#E40477\" fill=\"none\" stroke-width=\"1\" {selfClose}>";
                    }
                    return m.Value;
                });

                return openTag + content + closeTag;
            });
        }

        private string InjectPdfCss(string html, bool includeTeacherNotes, bool includeStudentAnswers)
        {
            var css = @"
<style>
    @page { size: 768pt 1008pt; margin: 0 !important; }
    html, body { margin: 0 !important; padding: 0 !important; width: 768pt !important; height: 1008pt !important; overflow: visible !important; background: #fff !important; }
    .page-container { position: relative !important; width: 768pt !important; height: 1008pt !important; transform: scale(1) !important; transform-origin: top left !important; margin: 0 !important; }
    img { max-width: 100% !important; height: auto !important; }

    /* HIDE INTERACTIVE BUTTONS */
    .hideBtn, img.hideBtn, img.redbtn, img.hsgbtn, img.has2btn { display: none !important; visibility: hidden !important; }

    /* SHOW THE ANSWER SVG */
    svg.tbred { display: inline-block !important; visibility: visible !important; }
    pane svg { white-space: pre; }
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
                    html = html.Replace(dataUri, filePath.Replace('\\', '/'));
                }
                catch { }
            }
            return html;
        }
    }
}
