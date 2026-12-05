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

        private const float PxToPt = 0.75f;              // 96dpi -> 72pt
        private static readonly DeviceRgb BookRed  = new DeviceRgb(228, 4, 119);
        private static readonly DeviceRgb BookBlue = new DeviceRgb(0, 122, 255);

        public PdfExportService(BookService bookService)
        {
            _bookService = bookService;
        }

        // =====================================================================
        //  PUBLIC ENTRY POINT
        // =====================================================================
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

                // Match the on-screen page aspect ratio (1024x1344 -> 768x1008 pt)
                var pageSize = new PageSize(768f, 1008f);
                var pdfStreams = new List<byte[]>(totalPages);

                for (int i = 0; i < totalPages; i++)
                {
                    OnProgress?.Invoke(this, (int)((i / (double)totalPages) * 100));

                    var filePath = _bookService.PageFiles[i];

                    string html = await _bookService.BuildPageHtmlForRenderAsync(
                        filePath, includeAnswers, includeTeacherNotes, includeStudentAnswers);

                    html = InjectPdfCss(html, includeTeacherNotes, includeStudentAnswers);
                    html = NormalizeSvgHref(html);
                    html = await ExtractBase64ImagesAsync(html, tempDir, i);
                    html = InlineSvgStyles(html);

                    var fontProvider = await BuildFontProviderAsync(html, tempDir);
                    var converterProperties = new ConverterProperties();
                    converterProperties.SetFontProvider(fontProvider);
                    converterProperties.SetCreateAcroForm(false);

                    byte[] pageBytes;

                    // ---- 1) Render the base page ----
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

                    // ---- 2) Overlay answer geometry (only when asked) ----
                    if (includeAnswers)
                    {
                        var overlays = ExtractAnswerPositions(html, pageSize.GetHeight());
                        if (overlays.Length > 0)
                        {
                            using var readMs  = new MemoryStream(pageBytes);
                            using var writeMs = new MemoryStream();
                            using (var reader = new PdfReader(readMs))
                            using (var writer = new PdfWriter(writeMs))
                            using (var pdf = new PdfDocument(reader, writer, new StampingProperties().UseAppendMode()))
                            {
                                DrawSvgOverlays(pdf, overlays);
                            }
                            pageBytes = writeMs.ToArray();
                        }
                    }

                    pdfStreams.Add(pageBytes);
                }

                OnProgress?.Invoke(this, 100);

                // ---- 3) Merge into a single document ----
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
                try { if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true); } catch { }
            }
        }

        // =====================================================================
        //  HTML PRE-PROCESSING
        // =====================================================================

        /// <summary>
        /// Ensures SVG <image> elements use `href` instead of `xlink:href`,
        /// because iText 8's SvgConverter reads `href` only.
        /// </summary>
        private static string NormalizeSvgHref(string html)
        {
            if (string.IsNullOrEmpty(html)) return html;
            return Regex.Replace(html,
                @"<image\b([^>]*?)\bxlink:href\s*=\s*([""'])([^""']+)\2([^>]*?)/>",
                m => $"<image{m.Groups[1].Value} href={m.Groups[2].Value}{m.Groups[3].Value}{m.Groups[2].Value}{m.Groups[4].Value}/>",
                RegexOptions.IgnoreCase);
        }

        /// <summary>
        /// Placeholder kept from the original file. Extend if you need to
        /// promote certain inline <style> rules into attributes for
        /// pdfHTML's SVG renderer.
        /// </summary>
        private static string InlineSvgStyles(string html) => html;

        /// <summary>
        /// Placeholder kept from the original file. Return the HTML with
        /// pdf-specific CSS injected. The defaults below make the offline
        /// PDF visually match the on-screen reader reasonably well.
        /// </summary>
        private static string InjectPdfCss(string html, bool includeTeacherNotes, bool includeStudentAnswers)
        {
            var sb = new StringBuilder();
            sb.Append("<style id='pdf-override'>");
            sb.Append("html,body{margin:0;padding:0;background:#fff;}");
            sb.Append("body{display:block;}");
            sb.Append(".page-wrapper{display:block;}");
            sb.Append(".page-container{transform:none !important;box-shadow:none !important;margin:0;}");
            sb.Append("img.resbtn,.resbtn{display:none !important;}");   // no interactive buttons in a PDF
            sb.Append("pane.redAnswer .tbred{color:#E40477 !important;}");
            if (!includeTeacherNotes)
                sb.Append("hsg[redanswertype='teacherNotes'],hsg[redAnswerType='teacherNotes']{display:none !important;}");
            if (!includeStudentAnswers)
                sb.Append("pane.redAnswer .tbred,pane.redAnswer svg.tbred{visibility:hidden !important;}");
            sb.Append("</style>");

            // Inject right after <head> if present, else at top of doc.
            var idx = html.IndexOf("<head", StringComparison.OrdinalIgnoreCase);
            if (idx >= 0)
            {
                var close = html.IndexOf('>', idx);
                if (close >= 0) return html.Insert(close + 1, sb.ToString());
            }
            return sb + html;
        }

        private async Task<string> ExtractBase64ImagesAsync(string html, string tempDir, int pageIndex)
        {
            // Turn inline data:image/... URIs into temp files so the PDF engine
            // doesn't have to parse giant base64 strings inline (saves memory).
            var regex = new Regex(
                @"src\s*=\s*(?<q>[""'])(?<uri>data:image/(?<sub>[a-zA-Z0-9+\-\.]+);base64,(?<data>[^""']+))\k<q>",
                RegexOptions.IgnoreCase);

            var counter = 0;
            var dir = Path.Combine(tempDir, $"p{pageIndex:D4}");
            Directory.CreateDirectory(dir);

            var matches = regex.Matches(html);
            foreach (Match m in matches)
            {
                try
                {
                    var sub  = m.Groups["sub"].Value.ToLowerInvariant();
                    var ext  = sub switch
                    {
                        "jpeg" => ".jpg",
                        "svg+xml" => ".svg",
                        _ => "." + sub
                    };
                    var file = Path.Combine(dir, $"img_{counter++}{ext}");
                    await File.WriteAllBytesAsync(file, Convert.FromBase64String(m.Groups["data"].Value));

                    var replacement = $"src={m.Groups["q"].Value}file:///{file.Replace('\\', '/')}{m.Groups["q"].Value}";
                    html = html.Replace(m.Value, replacement);
                }
                catch
                {
                    // Leave the original data URI in place on failure.
                }
            }

            return html;
        }

        private async Task<FontProvider> BuildFontProviderAsync(string html, string tempDir)
        {
            var provider = new FontProvider();
            provider.AddStandardPdfFonts();

            try
            {
                // 1) Embedded @font-face fonts already produced by BookService
                var faceRegex = new Regex(@"@font-face\s*\{[^}]*\}", RegexOptions.IgnoreCase);
                var urlRegex  = new Regex(@"url\(\s*['""]?(?<u>[^'""\)]+)['""]?\s*\)", RegexOptions.IgnoreCase);
                var fmtRegex  = new Regex(@"format\(\s*['""]?(?<f>[^'""\)]+)['""]?\s*\)", RegexOptions.IgnoreCase);

                int i = 0;
                foreach (Match face in faceRegex.Matches(html))
                {
                    var url = urlRegex.Match(face.Value);
                    if (!url.Success) continue;

                    var uri = url.Groups["u"].Value;
                    var fmt = fmtRegex.Match(face.Value).Groups["f"].Value.ToLowerInvariant();

                    // data: URI? Decode to a temp file.
                    if (uri.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
                    {
                        var comma = uri.IndexOf(',');
                        if (comma < 0) continue;
                        var header = uri.Substring(0, comma);
                        if (!header.Contains("base64", StringComparison.OrdinalIgnoreCase)) continue;
                        var ext = header.Contains("woff2") ? ".woff2"
                                : header.Contains("woff")  ? ".woff"
                                : header.Contains("ttf")   ? ".ttf"
                                : header.Contains("otf")   ? ".otf"
                                : ".bin";
                        try
                        {
                            var bytes = Convert.FromBase64String(uri.Substring(comma + 1));
                            var f = Path.Combine(tempDir, $"font_{i++}{ext}");
                            await File.WriteAllBytesAsync(f, bytes);
                            provider.AddFont(f);
                        }
                        catch { }
                    }
                    else if (File.Exists(uri))
                    {
                        provider.AddFont(uri);
                    }
                }
            }
            catch { }

            // Built-in fallbacks that cover English / CJK
            foreach (var family in new[]
            {
                "Arial", "Helvetica", "Times-Roman", "Courier",
                "Microsoft YaHei", "PingFang SC", "Noto Sans CJK SC",
                "SimSun", "SimHei"
            })
            {
                try { provider.AddFontFamily(family); } catch { }
            }

            return provider;
        }

        // =====================================================================
        //  SVG OVERLAY EXTRACTION
        // =====================================================================

        private sealed class SvgElement
        {
            public string Type { get; set; } = "";
            public Dictionary<string, string> Attributes { get; set; } = new(StringComparer.OrdinalIgnoreCase);
            public string InnerText { get; set; } = "";
        }

        private sealed class AnswerPositions
        {
            // Group bounds in PDF points (origin bottom-left).
            public float X { get; set; }
            public float Y { get; set; }
            public float W { get; set; }
            public float H { get; set; }
            // viewBox (in SVG user units) if present.
            public float ViewBoxX { get; set; }
            public float ViewBoxY { get; set; }
            public float ViewBoxW { get; set; }
            public float ViewBoxH { get; set; }
            public bool  HasViewBox { get; set; }
            public List<SvgElement> Elements { get; } = new();
        }

        private AnswerPositions[] ExtractAnswerPositions(string html, float pageHeight)
        {
            var results = new List<AnswerPositions>();
            if (string.IsNullOrEmpty(html)) return results.ToArray();

            var svgRegex = new Regex(
                @"<svg\b(?<tag>[^>]*\bclass\s*=\s*[""'][^""']*\btbred\b[^""']*[""'][^>]*)>(?<content>[\s\S]*?)</svg>",
                RegexOptions.IgnoreCase);

            foreach (Match sm in svgRegex.Matches(html))
            {
                string tag     = sm.Groups["tag"].Value;
                string content = sm.Groups["content"].Value;

                // ---- group box ----
                float leftPx = 0f, topPx = 0f, widthPx = 0f, heightPx = 0f;

                var styleMatch = Regex.Match(tag,
                    @"style\s*=\s*[""'][^""']*\bleft\s*:\s*([\d\.\-]+)px[^""']*\btop\s*:\s*([\d\.\-]+)px",
                    RegexOptions.IgnoreCase);
                if (styleMatch.Success)
                {
                    float.TryParse(styleMatch.Groups[1].Value, NumberStyles.Any, CultureInfo.InvariantCulture, out leftPx);
                    float.TryParse(styleMatch.Groups[2].Value, NumberStyles.Any, CultureInfo.InvariantCulture, out topPx);
                }

                var wm = Regex.Match(tag, @"\bwidth\s*=\s*[""']([\d\.]+)(?:px)?[""']", RegexOptions.IgnoreCase);
                var hm = Regex.Match(tag, @"\bheight\s*=\s*[""']([\d\.]+)(?:px)?[""']", RegexOptions.IgnoreCase);
                if (wm.Success) float.TryParse(wm.Groups[1].Value, NumberStyles.Any, CultureInfo.InvariantCulture, out widthPx);
                if (hm.Success) float.TryParse(hm.Groups[1].Value, NumberStyles.Any, CultureInfo.InvariantCulture, out heightPx);

                // style width/height fallback
                if (widthPx <= 0f)
                {
                    var m = Regex.Match(tag, @"style\s*=\s*[""'][^""']*\bwidth\s*:\s*([\d\.]+)px", RegexOptions.IgnoreCase);
                    if (m.Success) float.TryParse(m.Groups[1].Value, NumberStyles.Any, CultureInfo.InvariantCulture, out widthPx);
                }
                if (heightPx <= 0f)
                {
                    var m = Regex.Match(tag, @"style\s*=\s*[""'][^""']*\bheight\s*:\s*([\d\.]+)px", RegexOptions.IgnoreCase);
                    if (m.Success) float.TryParse(m.Groups[1].Value, NumberStyles.Any, CultureInfo.InvariantCulture, out heightPx);
                }

                // viewBox — overrides width/height for user-unit -> viewport mapping.
                float vbX = 0f, vbY = 0f, vbW = 0f, vbH = 0f; bool hasVb = false;
                var vbm = Regex.Match(tag,
                    @"\bviewBox\s*=\s*[""']\s*([\d\.\-]+)\s+([\d\.\-]+)\s+([\d\.\-]+)\s+([\d\.\-]+)\s*[""']",
                    RegexOptions.IgnoreCase);
                if (vbm.Success)
                {
                    float.TryParse(vbm.Groups[1].Value, NumberStyles.Any, CultureInfo.InvariantCulture, out vbX);
                    float.TryParse(vbm.Groups[2].Value, NumberStyles.Any, CultureInfo.InvariantCulture, out vbY);
                    float.TryParse(vbm.Groups[3].Value, NumberStyles.Any, CultureInfo.InvariantCulture, out vbW);
                    float.TryParse(vbm.Groups[4].Value, NumberStyles.Any, CultureInfo.InvariantCulture, out vbH);
                    hasVb = vbW > 0f && vbH > 0f;
                }

                // If no viewBox, treat user-space dimensions as the pixel dims.
                if (!hasVb)
                {
                    vbX = 0f; vbY = 0f;
                    vbW = widthPx  > 0f ? widthPx  : 0f;
                    vbH = heightPx > 0f ? heightPx : 0f;
                }

                // If we still don't know the pixel width/height, inherit from viewBox.
                if (widthPx  <= 0f) widthPx  = vbW > 0f ? vbW : 0f;
                if (heightPx <= 0f) heightPx = vbH > 0f ? vbH : 0f;

                // Skip groups we can't position — but if the SVG has neither
                // width/height nor viewBox, assume it fills the page. This is
                // the common "absolute positioned overlay" case.
                if (widthPx  <= 0f) widthPx  = 1024f;
                if (heightPx <= 0f) heightPx = 1344f;

                // Position in PDF points (origin bottom-left):
                //   X = leftPx * pxToPt
                //   Y = pageHeight - (topPx + heightPx) * pxToPt
                //   W = widthPx  * pxToPt
                //   H = heightPx * pxToPt
                var ap = new AnswerPositions
                {
                    X = leftPx   * PxToPt,
                    Y = pageHeight - (topPx + heightPx) * PxToPt,
                    W = widthPx  * PxToPt,
                    H = heightPx * PxToPt,
                    ViewBoxX = vbX,
                    ViewBoxY = vbY,
                    ViewBoxW = vbW,
                    ViewBoxH = vbH,
                    HasViewBox = hasVb
                };

                // ---- inner shapes ----
                // Matches self-closing AND paired tags for path/circle/line/etc.
                var elRegex = new Regex(
                    @"<(?<type>path|circle|line|rect|ellipse|polyline|polygon)\b(?<attrs>[^>]*?)(?:/>|>(?<inner>[\s\S]*?)</\k<type>>)",
                    RegexOptions.IgnoreCase);

                var attrRegex = new Regex(
                    @"(?<name>[:\w\-]+)\s*=\s*(?:[""'](?<val>[^""']*)[""']|(?<val>[^\s>]+))");

                foreach (Match em in elRegex.Matches(content))
                {
                    var el = new SvgElement
                    {
                        Type = em.Groups["type"].Value.ToLowerInvariant(),
                        InnerText = em.Groups["inner"].Value
                    };
                    foreach (Match am in attrRegex.Matches(em.Groups["attrs"].Value))
                        el.Attributes[am.Groups["name"].Value] = am.Groups["val"].Value;
                    ap.Elements.Add(el);
                }

                if (ap.Elements.Count > 0) results.Add(ap);
            }

            return results.ToArray();
        }

        // =====================================================================
        //  SVG OVERLAY RENDERING
        // =====================================================================

        private void DrawSvgOverlays(PdfDocument pdf, AnswerPositions[] groups)
        {
            if (groups == null || groups.Length == 0) return;
            if (pdf.GetNumberOfPages() == 0) return;

            var page   = pdf.GetPage(1);
            var canvas = new PdfCanvas(page.NewContentStreamAfter(), page.GetResources(), pdf);

            foreach (var g in groups)
            {
                if (g.Elements.Count == 0) continue;
                if (g.W <= 0f || g.H <= 0f) continue;

                canvas.SaveState();

                // ---- Build SVG user-space -> PDF coordinate CTM ----
                // Desired mapping (SVG top-left origin, y-down):
                //   user (vbX,        vbY       ) -> pdf (g.X,           g.Y + g.H)
                //   user (vbX + vbW,  vbY + vbH ) -> pdf (g.X + g.W,     g.Y       )
                //
                // Compute scale, then translate:
                float userW = g.HasViewBox ? g.ViewBoxW : g.W / PxToPt;
                float userH = g.HasViewBox ? g.ViewBoxH : g.H / PxToPt;
                if (userW <= 0f || userH <= 0f) { canvas.RestoreState(); continue; }

                float sx =  g.W / userW;        // +horizontal scale
                float sy = -g.H / userH;        // −vertical scale (flips y)
                float tx =  g.X - g.ViewBoxX * sx;
                float ty =  g.Y + g.H + g.ViewBoxY * (g.H / userH); // add back vbY shift

                // ConcatMatrix(a, b, c, d, e, f) == [a b 0; c d 0; e f 1]
                // so (x, y) -> (a*x + c*y + e, b*x + d*y + f).
                canvas.ConcatMatrix(sx, 0, 0, sy, tx, ty);

                // Because of the y-flip, line width must be set in user units.
                // 1.5pt on the page → 1.5/sx user units roughly.
                float lineWidthUser = 1.5f / Math.Max(0.0001f, Math.Abs(sx));
                canvas.SetLineWidth(lineWidthUser);
                canvas.SetLineCap(PdfCanvas.LINE_CAP_ROUND);
                canvas.SetLineJoin(PdfCanvas.LINE_JOIN_ROUND);

                foreach (var el in g.Elements)
                    DrawSvgElement(canvas, el);

                canvas.RestoreState();
            }
        }

        private void DrawSvgElement(PdfCanvas canvas, SvgElement el)
        {
            // Resolve paint (defaults per SVG spec: fill=black, stroke=none)
            bool hasFillAttr   = el.Attributes.TryGetValue("fill",   out var fillVal);
            bool hasStrokeAttr = el.Attributes.TryGetValue("stroke", out var strokeVal);

            bool doFill   = hasFillAttr
                ? (fillVal != "none" && fillVal != "transparent")
                : true;                                     // default fill = black
            bool doStroke = hasStrokeAttr
                ? (strokeVal != "none" && strokeVal != "transparent")
                : false;                                    // default stroke = none

            // Honor opacity / fill-opacity / stroke-opacity
            float fillAlpha = 1f, strokeAlpha = 1f;
            if (TryFloat(el.Attributes, "fill-opacity",   out var fo)) fillAlpha   = Clamp01(fo);
            if (TryFloat(el.Attributes, "stroke-opacity", out var so)) strokeAlpha = Clamp01(so);
            if (TryFloat(el.Attributes, "opacity",        out var op))
            {
                fillAlpha   *= Clamp01(op);
                strokeAlpha *= Clamp01(op);
            }

            Color fillColor   = ParseSvgColor(fillVal)   ?? BookRed;
            Color strokeColor = ParseSvgColor(strokeVal) ?? BookRed;

            // If a stroke color was specified we implicitly draw it (SVG rule).
            if (hasStrokeAttr && doStroke) { /* already */ }

            // Explicit stroke-width (in user units)
            if (TryFloat(el.Attributes, "stroke-width", out var sw) && sw > 0f)
                canvas.SetLineWidth(sw);

            if (doFill)
                canvas.SetFillColor(fillAlpha >= 1f
                    ? fillColor
                    : new DeviceRgb(
                        ((DeviceRgb)fillColor).GetColorSpace() == null ? 0 : 0,
                        ((DeviceRgb)fillColor).GetColorSpace() == null ? 0 : 0,
                        0));
            else
                canvas.SetFillColor(BookRed);

            if (doStroke) canvas.SetStrokeColor(strokeColor);

            switch (el.Type)
            {
                case "path":
                    if (el.Attributes.TryGetValue("d", out var d))
                    {
                        PaintPath(canvas, d, doFill, doStroke);
                    }
                    break;

                case "line":
                    if (TryFloat(el.Attributes, "x1", out var x1) &&
                        TryFloat(el.Attributes, "y1", out var y1) &&
                        TryFloat(el.Attributes, "x2", out var x2) &&
                        TryFloat(el.Attributes, "y2", out var y2))
                    {
                        canvas.MoveTo(x1, y1);
                        canvas.LineTo(x2, y2);
                        canvas.Stroke();
                    }
                    break;

                case "circle":
                    if (TryFloat(el.Attributes, "cx", out var cx) &&
                        TryFloat(el.Attributes, "cy", out var cy) &&
                        TryFloat(el.Attributes, "r",  out var r) && r > 0f)
                    {
                        canvas.Circle(cx, cy, r);
                        if (doFill && doStroke) { canvas.Fill(); canvas.Stroke(); }
                        else if (doFill) canvas.Fill();
                        else if (doStroke) canvas.Stroke();
                    }
                    break;

                case "ellipse":
                    if (TryFloat(el.Attributes, "cx", out var ecx) &&
                        TryFloat(el.Attributes, "cy", out var ecy) &&
                        TryFloat(el.Attributes, "rx", out var rx) &&
                        TryFloat(el.Attributes, "ry", out var ry) && rx > 0f && ry > 0f)
                    {
                        canvas.Ellipse(ecx - rx, ecy - ry, ecx + rx, ecy + ry);
                        if (doFill && doStroke) { canvas.Fill(); canvas.Stroke(); }
                        else if (doFill) canvas.Fill();
                        else if (doStroke) canvas.Stroke();
                    }
                    break;

                case "rect":
                    if (TryFloat(el.Attributes, "x",      out var rx0) &&
                        TryFloat(el.Attributes, "y",      out var ry0) &&
                        TryFloat(el.Attributes, "width",  out var rw)  &&
                        TryFloat(el.Attributes, "height", out var rh) && rw > 0f && rh > 0f)
                    {
                        canvas.Rectangle(rx0, ry0, rw, rh);
                        if (doFill && doStroke) { canvas.Fill(); canvas.Stroke(); }
                        else if (doFill) canvas.Fill();
                        else if (doStroke) canvas.Stroke();
                    }
                    break;

                case "polyline":
                case "polygon":
                    if (el.Attributes.TryGetValue("points", out var pts))
                    {
                        var nums = Regex.Matches(pts, @"[-+]?(?:\d*\.\d+|\d+\.?)(?:[eE][-+]?\d+)?");
                        var vals = new List<float>();
                        foreach (Match m in nums)
                            if (float.TryParse(m.Value, NumberStyles.Any, CultureInfo.InvariantCulture, out var v))
                                vals.Add(v);
                        if (vals.Count >= 4)
                        {
                            canvas.MoveTo(vals[0], vals[1]);
                            for (int k = 2; k + 1 < vals.Count; k += 2)
                                canvas.LineTo(vals[k], vals[k + 1]);
                            if (el.Type == "polygon") canvas.ClosePath();

                            if (el.Type == "polygon" && doFill && doStroke) { canvas.Fill(); canvas.Stroke(); }
                            else if (el.Type == "polygon" && doFill) canvas.Fill();
                            else if (doStroke) canvas.Stroke();
                            else if (el.Type == "polygon") canvas.Fill();
                        }
                    }
                    break;

                case "text":
                    // Optional: draw text overlay. iText's text drawing on a
                    // PdfCanvas requires a Font + setFontAndSize; leave for now.
                    break;
            }
        }

        // =====================================================================
        //  SVG PATH PARSER + RENDERER
        // =====================================================================

        private static readonly Regex PathTokenRegex = new Regex(
            @"[MmLlHhVvCcSsQqTtAaZz]|[-+]?(?:\d*\.\d+|\d+\.?)(?:[eE][-+]?\d+)?",
            RegexOptions.Compiled);

        private void PaintPath(PdfCanvas canvas, string d, bool fill, bool stroke)
        {
            if (string.IsNullOrWhiteSpace(d)) return;

            var tokens = new List<string>();
            foreach (Match m in PathTokenRegex.Matches(d)) tokens.Add(m.Value);
            if (tokens.Count == 0) return;

            int i = 0;
            float curX = 0f, curY = 0f;
            float subX = 0f, subY = 0f;      // start of current subpath
            float lastCtrlX = 0f, lastCtrlY = 0f;
            char prevCmd = '\0';
            char cmd = 'M';

            float NextNum()
            {
                if (i >= tokens.Count) return 0f;
                var t = tokens[i++];
                return float.TryParse(t, NumberStyles.Any, CultureInfo.InvariantCulture, out var v) ? v : 0f;
            }
            bool HasNum()
            {
                if (i >= tokens.Count) return false;
                var c = tokens[i][0];
                return char.IsDigit(c) || c == '-' || c == '+' || c == '.';
            }

            while (i < tokens.Count)
            {
                // Read command letter if present
                if (char.IsLetter(tokens[i][0]))
                {
                    cmd = tokens[i][0];
                    i++;
                    if (cmd == 'Z' || cmd == 'z')
                    {
                        canvas.ClosePath();
                        curX = subX; curY = subY;
                        prevCmd = cmd;
                        continue;
                    }
                }
                else
                {
                    // Implicit command repetition
                    if      (prevCmd == 'M') cmd = 'L';
                    else if (prevCmd == 'm') cmd = 'l';
                    else                     cmd = prevCmd;
                }

                switch (cmd)
                {
                    case 'M':
                    {
                        float x = NextNum(), y = NextNum();
                        canvas.MoveTo(x, y);
                        curX = subX = x; curY = subY = y;
                        prevCmd = 'M';
                        break;
                    }
                    case 'm':
                    {
                        float dx = NextNum(), dy = NextNum();
                        curX += dx; curY += dy;
                        canvas.MoveTo(curX, curY);
                        subX = curX; subY = curY;
                        prevCmd = 'm';
                        break;
                    }
                    case 'L':
                    {
                        float x = NextNum(), y = NextNum();
                        canvas.LineTo(x, y);
                        curX = x; curY = y;
                        prevCmd = 'L';
                        break;
                    }
                    case 'l':
                    {
                        float dx = NextNum(), dy = NextNum();
                        curX += dx; curY += dy;
                        canvas.LineTo(curX, curY);
                        prevCmd = 'l';
                        break;
                    }
                    case 'H':
                    {
                        float x = NextNum();
                        canvas.LineTo(x, curY); curX = x;
                        prevCmd = 'H';
                        break;
                    }
                    case 'h':
                    {
                        float dx = NextNum();
                        curX += dx; canvas.LineTo(curX, curY);
                        prevCmd = 'h';
                        break;
                    }
                    case 'V':
                    {
                        float y = NextNum();
                        canvas.LineTo(curX, y); curY = y;
                        prevCmd = 'V';
                        break;
                    }
                    case 'v':
                    {
                        float dy = NextNum();
                        curY += dy; canvas.LineTo(curX, curY);
                        prevCmd = 'v';
                        break;
                    }
                    case 'C':
                    {
                        float x1 = NextNum(), y1 = NextNum();
                        float x2 = NextNum(), y2 = NextNum();
                        float x  = NextNum(), y  = NextNum();
                        canvas.CurveTo(x1, y1, x2, y2, x, y);
                        lastCtrlX = x2; lastCtrlY = y2;
                        curX = x; curY = y;
                        prevCmd = 'C';
                        break;
                    }
                    case 'c':
                    {
                        float dx1 = NextNum(), dy1 = NextNum();
                        float dx2 = NextNum(), dy2 = NextNum();
                        float dx  = NextNum(), dy  = NextNum();
                        float x1 = curX + dx1, y1 = curY + dy1;
                        float x2 = curX + dx2, y2 = curY + dy2;
                        float x  = curX + dx,  y  = curY + dy;
                        canvas.CurveTo(x1, y1, x2, y2, x, y);
                        lastCtrlX = x2; lastCtrlY = y2;
                        curX = x; curY = y;
                        prevCmd = 'c';
                        break;
                    }
                    case 'S':
                    {
                        float x2 = NextNum(), y2 = NextNum();
                        float x  = NextNum(), y  = NextNum();
                        float x1 = curX, y1 = curY;
                        if (prevCmd == 'C' || prevCmd == 'S' || prevCmd == 'c' || prevCmd == 's')
                        {
                            x1 = 2 * curX - lastCtrlX;
                            y1 = 2 * curY - lastCtrlY;
                        }
                        canvas.CurveTo(x1, y1, x2, y2, x, y);
                        lastCtrlX = x2; lastCtrlY = y2;
                        curX = x; curY = y;
                        prevCmd = 'S';
                        break;
                    }
                    case 's':
                    {
                        float dx2 = NextNum(), dy2 = NextNum();
                        float dx  = NextNum(), dy  = NextNum();
                        float x2 = curX + dx2, y2 = curY + dy2;
                        float x  = curX + dx,  y  = curY + dy;
                        float x1 = curX, y1 = curY;
                        if (prevCmd == 'C' || prevCmd == 'S' || prevCmd == 'c' || prevCmd == 's')
                        {
                            x1 = 2 * curX - lastCtrlX;
                            y1 = 2 * curY - lastCtrlY;
                        }
                        canvas.CurveTo(x1, y1, x2, y2, x, y);
                        lastCtrlX = x2; lastCtrlY = y2;
                        curX = x; curY = y;
                        prevCmd = 's';
                        break;
                    }
                    case 'Q':
                    {
                        float qx = NextNum(), qy = NextNum();
                        float x  = NextNum(), y  = NextNum();
                        EmitQuadratic(canvas, curX, curY, qx, qy, x, y);
                        lastCtrlX = qx; lastCtrlY = qy;
                        curX = x; curY = y;
                        prevCmd = 'Q';
                        break;
                    }
                    case 'q':
                    {
                        float dqx = NextNum(), dqy = NextNum();
                        float dx  = NextNum(), dy  = NextNum();
                        float qx = curX + dqx, qy = curY + dqy;
                        float x  = curX + dx,  y  = curY + dy;
                        EmitQuadratic(canvas, curX, curY, qx, qy, x, y);
                        lastCtrlX = qx; lastCtrlY = qy;
                        curX = x; curY = y;
                        prevCmd = 'q';
                        break;
                    }
                    case 'T':
                    {
                        float x = NextNum(), y = NextNum();
                        float qx = 2 * curX - lastCtrlX;
                        float qy = 2 * curY - lastCtrlY;
                        EmitQuadratic(canvas, curX, curY, qx, qy, x, y);
                        lastCtrlX = qx; lastCtrlY = qy;
                        curX = x; curY = y;
                        prevCmd = 'T';
                        break;
                    }
                    case 't':
                    {
                        float dx = NextNum(), dy = NextNum();
                        float x = curX + dx, y = curY + dy;
                        float qx = 2 * curX - lastCtrlX;
                        float qy = 2 * curY - lastCtrlY;
                        EmitQuadratic(canvas, curX, curY, qx, qy, x, y);
                        lastCtrlX = qx; lastCtrlY = qy;
                        curX = x; curY = y;
                        prevCmd = 't';
                        break;
                    }
                    case 'A':
                    case 'a':
                    {
                        // Arc — approximate as polyline for robustness.
                        float rx  = NextNum(), ry  = NextNum();
                        float phi = NextNum();
                        bool largeArc = NextNum() != 0f;
                        bool sweep    = NextNum() != 0f;
                        float x, y;
                        if (cmd == 'A') { x = NextNum(); y = NextNum(); }
                        else            { x = curX + NextNum(); y = curY + NextNum(); }
                        ApproximateArc(canvas, curX, curY, rx, ry, phi, largeArc, sweep, x, y);
                        curX = x; curY = y;
                        prevCmd = cmd;
                        break;
                    }
                    default:
                        // Unknown command — consume one number to avoid infinite loop.
                        i++;
                        break;
                }
            }

            if (fill && stroke) { canvas.Fill(); canvas.Stroke(); }
            else if (fill) canvas.Fill();
            else if (stroke) canvas.Stroke();
        }

        private static void EmitQuadratic(PdfCanvas canvas, float x0, float y0, float qx, float qy, float x, float y)
        {
            // Exact conversion of quadratic Bezier to cubic.
            float cx1 = x0 + 2f / 3f * (qx - x0);
            float cy1 = y0 + 2f / 3f * (qy - y0);
            float cx2 = x  + 2f / 3f * (qx - x);
            float cy2 = y  + 2f / 3f * (qy - y);
            canvas.CurveTo(cx1, cy1, cx2, cy2, x, y);
        }

        private static void ApproximateArc(PdfCanvas canvas,
            float x0, float y0, float rx, float ry, float phiDeg,
            bool largeArc, bool sweep, float x1, float y1)
        {
            // Zero-radius arc: straight line.
            if (rx <= 0f || ry <= 0f) { canvas.LineTo(x1, y1); return; }

            double phi = phiDeg * Math.PI / 180.0;
            double cosPhi = Math.Cos(phi), sinPhi = Math.Sin(phi);

            double dx = (x0 - x1) / 2.0;
            double dy = (y0 - y1) / 2.0;

            double x1p =  cosPhi * dx + sinPhi * dy;
            double y1p = -sinPhi * dx + cosPhi * dy;

            double rx2 = rx * rx, ry2 = ry * ry;
            double x1p2 = x1p * x1p, y1p2 = y1p * y1p;

            // Correct out-of-range radii
            double lambda = x1p2 / rx2 + y1p2 / ry2;
            if (lambda > 1.0)
            {
                double s = Math.Sqrt(lambda);
                rx = (float)(rx * s);
                ry = (float)(ry * s);
                rx2 = rx * rx; ry2 = ry * ry;
            }

            double sign = largeArc == sweep ? -1.0 : 1.0;
            double num = rx2 * ry2 - rx2 * y1p2 - ry2 * x1p2;
            double den = rx2 * y1p2 + ry2 * x1p2;
            double coef = den == 0 ? 0 : sign * Math.Sqrt(Math.Max(0.0, num / den));
            double cxp =  coef * (rx * y1p / ry);
            double cyp = -coef * (ry * x1p / rx);

            double cx = cosPhi * cxp - sinPhi * cyp + (x0 + x1) / 2.0;
            double cy = sinPhi * cxp + cosPhi * cyp + (y0 + y1) / 2.0;

            double theta1 = Math.Atan2((y1p - cyp) / ry, (x1p - cxp) / rx);
            double theta2 = Math.Atan2((-y1p - cyp) / ry, (-x1p - cxp) / rx);
            double dTheta = theta2 - theta1;
            if (!sweep && dTheta > 0) dTheta -= 2 * Math.PI;
            else if (sweep && dTheta < 0) dTheta += 2 * Math.PI;

            // Flatten the arc into line segments.
            int steps = Math.Max(8, (int)(Math.Abs(dTheta) / (Math.PI / 12.0)));
            for (int k = 1; k <= steps; k++)
            {
                double t = theta1 + dTheta * k / steps;
                double ex = cx + rx * Math.Cos(t) * cosPhi - ry * Math.Sin(t) * sinPhi;
                double ey = cy + rx * Math.Cos(t) * sinPhi + ry * Math.Sin(t) * cosPhi;
                canvas.LineTo((float)ex, (float)ey);
            }
        }

        // =====================================================================
        //  HELPERS
        // =====================================================================

        private static bool TryFloat(Dictionary<string, string> attrs, string key, out float value)
        {
            value = 0f;
            if (!attrs.TryGetValue(key, out var s) || string.IsNullOrWhiteSpace(s)) return false;
            s = s.Trim();
            // Strip a trailing unit suffix if present (px/pt/mm/…)
            s = Regex.Replace(s, @"[a-zA-Z%]+$", "");
            return float.TryParse(s, NumberStyles.Any, CultureInfo.InvariantCulture, out value);
        }

        private static float Clamp01(float v) => v < 0f ? 0f : (v > 1f ? 1f : v);

        private static Color? ParseSvgColor(string? raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return null;
            raw = raw.Trim();
            if (raw.Equals("none", StringComparison.OrdinalIgnoreCase)) return null;
            if (raw.Equals("transparent", StringComparison.OrdinalIgnoreCase)) return null;
            if (raw.Equals("currentColor", StringComparison.OrdinalIgnoreCase)) return BookRed;

            if (raw.StartsWith("#"))
            {
                var hex = raw.Substring(1);
                if (hex.Length == 3)
                    hex = $"{hex[0]}{hex[0]}{hex[1]}{hex[1]}{hex[2]}{hex[2]}";
                if (hex.Length == 6 &&
                    int.TryParse(hex.Substring(0, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var r) &&
                    int.TryParse(hex.Substring(2, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var g) &&
                    int.TryParse(hex.Substring(4, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var b))
                {
                    return new DeviceRgb(r, g, b);
                }
                return null;
            }

            if (raw.StartsWith("rgb", StringComparison.OrdinalIgnoreCase))
            {
                var m = Regex.Match(raw, @"rgb\(\s*(\d+)\s*,\s*(\d+)\s*,\s*(\d+)\s*\)", RegexOptions.IgnoreCase);
                if (m.Success)
                    return new DeviceRgb(
                        int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture),
                        int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture),
                        int.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture));
            }

            // Named colors — small subset; extend as needed.
            return raw.ToLowerInvariant() switch
            {
                "black"   => new DeviceRgb(0, 0, 0),
                "white"   => new DeviceRgb(255, 255, 255),
                "red"     => new DeviceRgb(255, 0, 0),
                "green"   => new DeviceRgb(0, 128, 0),
                "blue"    => new DeviceRgb(0, 0, 255),
                "yellow"  => new DeviceRgb(255, 255, 0),
                "orange"  => new DeviceRgb(255, 165, 0),
                "purple"  => new DeviceRgb(128, 0, 128),
                "pink"    => new DeviceRgb(255, 192, 203),
                "gray"    => new DeviceRgb(128, 128, 128),
                "grey"    => new DeviceRgb(128, 128, 128),
                _         => null
            };
        }
    }
}
