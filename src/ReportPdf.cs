using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;

namespace RevitBackVer
{
    /// <summary>
    /// Writes the import report as a PDF: one card per element that did not come back as a native
    /// element, and one per item that could not be transferred, each with its picture, location and type.
    /// Text is real PDF text (selectable, sharp at any zoom) in an embedded Windows font; pictures are embedded at full resolution.
    /// </summary>
    public static class ReportPdf
    {
        const double W = PdfDoc.W, H = PdfDoc.H; // A4 layout units (150 dpi)
        const int Margin = 70, CardH = 360, Img = 330;

        public static void Write(string pdfPath, ImportReport r, ZipArchive zip, string xlsxName)
        {
            var pdf = new PdfDoc();
            var doc = new Painter(pdf, "BackVer – Downgrade report  ·  " + r.SourceFile + "  ·  Revit " + r.SourceRevitVersion + " → " + r.TargetRevitVersion);
            var lost = r.Lost ?? new List<LostItem>();

            doc.Summary(r, xlsxName);

            // Overview: one plan per level, every problem spot coloured.
            var levels = r.LevelImages ?? new List<LevelImage>();
            if (levels.Count > 0)
            {
                doc.Section("Overview by level", "Red: cannot be transferred. Orange: kept as a shape (geometry and parameters kept, no longer a family). Everything else is grey.");
                foreach (var l in levels)
                    doc.Figure(Image(zip, l.Image, false), $"{l.Level}  ·  plan \"{l.View}\"  ·  {l.Red} not transferred, {l.Orange} kept as shapes");
            }

            // Real losses get a picture card, one per family type and reason.
            var cards = r.Items.Where(i => i.Status == "failed")
                .Select(i => new Row(StatusLabel(i.Status), i.Category, Join(i.Family, i.Type), i.Note, i.SourceId, i.LevelName, i.View, i.Image))
                .Concat(lost.Select(l => new Row("Not transferred", l.Category, Join(l.Family, l.Type), l.Reason, l.Id, l.LevelName, l.View, l.Image)))
                .GroupBy(x => (x.Status, x.Category, x.Type, x.Reason))
                .OrderByDescending(g => g.Count()).ToList();
            doc.Section($"A. Lost: not transferred or not rebuilt ({cards.Sum(g => g.Count())} items in {cards.Count} groups)",
                "One card per family type and reason. The picture shows the items of the group in red. Every ID is in the Excel file.");
            foreach (var g in cards)
            {
                var first = g.First();
                doc.Card(first.Status, first.Status == "Not rebuilt" ? (185, 28, 28) : (185, 28, 28), Image(zip, g.Select(x => x.Image).FirstOrDefault(x => x != null), true), new[]
                {
                    ("Category", first.Category),
                    ("Family / Type", first.Type),
                    ("Count", g.Count().ToString()),
                    ("Reason", first.Reason),
                    ("Levels", Distinct(g.Select(x => x.Level))),
                    ("Views", Distinct(g.Select(x => x.View))),
                    ("IDs", IdList(g.Select(x => x.Id))),
                });
            }

            // Everything else that changed: a table, no pictures.
            var kept = r.Items.Where(i => i.Status == "geometry" || i.Status == "skipped" || i.Status == "native" && i.Note != null)
                .GroupBy(i => (StatusLabel(i.Status), i.Category, Join(i.Family, i.Type), i.Note ?? (i.Status == "geometry" ? "No native equivalent in the older version" : "")))
                .OrderBy(g => g.Key.Item1).ThenByDescending(g => g.Count()).ToList();
            doc.Section($"B. Kept with changes ({kept.Sum(g => g.Count())} items in {kept.Count} groups)",
                "Kept as shape: same geometry, materials, category and parameters, but no longer a family or system element. Partly kept: rebuilt natively, but a setting or part of the shape differs (see Reason).");
            doc.Table(new[] { "Result", "Category", "Family / Type", "Count", "Reason" }, new double[] { 150, 190, 300, 70, 390 },
                kept.Select(g => new[] { g.Key.Item1, g.Key.Item2, g.Key.Item3, g.Count().ToString(), g.Key.Item4 }));

            pdf.Save(pdfPath);
        }

        class Row
        {
            public string Status, Category, Type, Reason, Level, View, Image; public long Id;
            public Row(string st, string c, string t, string r, long id, string l, string v, string img) { Status = st; Category = c; Type = t; Reason = r; Id = id; Level = l; View = v; Image = img; }
        }

        internal static string Distinct(IEnumerable<string> xs)
        {
            var d = xs.Where(x => !string.IsNullOrEmpty(x)).Distinct().ToList();
            return d.Count <= 4 ? string.Join(", ", d) : string.Join(", ", d.Take(4)) + $" and {d.Count - 4} more";
        }

        internal static string IdList(IEnumerable<long> ids)
        {
            var l = ids.ToList();
            return l.Count <= 12 ? string.Join(", ", l) : string.Join(", ", l.Take(12)) + $" … and {l.Count - 12} more (see Excel)";
        }

        static string StatusLabel(string s) => s == "failed" ? "Not rebuilt" : s == "geometry" ? "Kept as shape" : s == "native" ? "Partly kept" : "Skipped";
        static (int, int, int) StatusColor(string s) => s == "failed" ? (185, 28, 28) : s == "geometry" ? (180, 83, 9) : s == "native" ? (21, 128, 61) : (55, 48, 163);
        internal static string Join(string a, string b) => string.Join(" : ", new[] { a, b }.Where(x => !string.IsNullOrEmpty(x)));

        static Bitmap Image(ZipArchive zip, string entry, bool trim)
        {
            if (zip == null || string.IsNullOrEmpty(entry)) return null;
            try
            {
                var e = zip.GetEntry(entry);
                if (e == null) return null;
                using (var s = e.Open())
                using (var ms = new MemoryStream())
                {
                    s.CopyTo(ms);
                    return Image(ms.ToArray(), trim);
                }
            }
            catch { return null; }
        }

        internal static Bitmap Image(byte[] png, bool trim)
        {
            if (png == null) return null;
            try
            {
                using (var ms = new MemoryStream(png))
                using (var tmp = new Bitmap(ms)) return trim ? Trim(tmp) : new Bitmap(tmp);
            }
            catch { return null; }
        }

        /// <summary>Crops the white margin around a picture so the element fills the frame.</summary>
        static Bitmap Trim(Bitmap src)
        {
            var bmp = new Bitmap(src.Width, src.Height, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(bmp)) { g.Clear(Color.White); g.DrawImage(src, 0, 0, src.Width, src.Height); }
            var data = bmp.LockBits(new Rectangle(0, 0, bmp.Width, bmp.Height), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            var px = new int[data.Stride / 4 * bmp.Height];
            System.Runtime.InteropServices.Marshal.Copy(data.Scan0, px, 0, px.Length);
            int stride = data.Stride / 4;
            bmp.UnlockBits(data);
            int minX = bmp.Width, minY = bmp.Height, maxX = -1, maxY = -1;
            for (int y = 0; y < bmp.Height; y++)
                for (int x = 0; x < bmp.Width; x++)
                {
                    int c = px[y * stride + x];
                    int r = (c >> 16) & 255, gg = (c >> 8) & 255, b = c & 255;
                    if (r > 245 && gg > 245 && b > 245) continue;
                    if (x < minX) minX = x; if (x > maxX) maxX = x;
                    if (y < minY) minY = y; if (y > maxY) maxY = y;
                }
            if (maxX < 0) return bmp;
            int pad = 6;
            var rect = Rectangle.FromLTRB(Math.Max(0, minX - pad), Math.Max(0, minY - pad), Math.Min(bmp.Width, maxX + pad + 1), Math.Min(bmp.Height, maxY + pad + 1));
            var cropped = bmp.Clone(rect, PixelFormat.Format32bppArgb);
            bmp.Dispose();
            return cropped;
        }

        internal class Painter
        {
            readonly PdfDoc _pdf;
            readonly string _header;
            readonly PdfFont _reg, _bold;
            double _y; int _pageNo;
            static readonly (int, int, int) Ink = (29, 35, 48), Mute = (102, 112, 133), LineC = (228, 231, 236), White = (255, 255, 255);

            public Painter(PdfDoc pdf, string header)
            {
                _pdf = pdf; _header = header;
                var fonts = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Fonts");
                string Pick(params string[] names) => names.Select(n => Path.Combine(fonts, n)).FirstOrDefault(File.Exists)
                    ?? throw new FileNotFoundException("No TrueType font found in " + fonts);
                _reg = _pdf.AddFont(Pick("segoeui.ttf", "arial.ttf", "tahoma.ttf"));
                _bold = _pdf.AddFont(Pick("segoeuib.ttf", "arialbd.ttf", "tahomabd.ttf", "segoeui.ttf", "arial.ttf"));
                NewPage();
            }

            void NewPage()
            {
                _pdf.NewPage();
                _pageNo++;
                _pdf.Text(_reg, 16, Mute, Margin, 30, _reg.Fit(_header, 16, W - 2 * Margin - 120));
                _pdf.Text(_reg, 16, Mute, W - Margin - 80, 30, "Page " + _pageNo);
                _y = 80;
            }

            void Need(double h) { if (_y + h > H - Margin) NewPage(); }

            public void Summary(ImportReport r, string xlsxName)
            {
                _pdf.Text(_bold, 34, Ink, Margin, _y, "Revit downgrade report"); _y += 60;
                _y += _pdf.TextBox(_reg, 20, Mute, Margin, _y, W - 2 * Margin, 2, $"{r.SourceFile}   ·   Revit {r.SourceRevitVersion} → {r.TargetRevitVersion}   ·   {r.ImportedAt}") + 24;
                var stats = new[]
                {
                    ("Rebuilt natively", r.Native, (22, 163, 74)),
                    ("Kept as shapes", r.Geometry, (180, 83, 9)),
                    ("Skipped", r.Skipped, (55, 48, 163)),
                    ("Not rebuilt", r.Failed, (185, 28, 28)),
                    ("Not transferred (2D, links...)", r.Lost?.Count ?? 0, (185, 28, 28)),
                };
                Stats(stats);
                _pdf.Text(_reg, 20, Ink, Margin, _y, $"Parameter values written: {r.ParamsSet}   ·   not written: {r.ParamsFailed}"); _y += 36;
                if (xlsxName != null) { _pdf.Text(_reg, 20, Ink, Margin, _y, "Full list with every element ID: " + xlsxName); _y += 36; }
                _y += 14;

                _pdf.Text(_bold, 26, Ink, Margin, _y, "By category"); _y += 44;
                var rows = r.Items.GroupBy(i => i.Category ?? "")
                    .Select(g => (g.Key, g.Count(x => x.Status == "native"), g.Count(x => x.Status == "geometry"), g.Count(x => x.Status == "skipped"), g.Count(x => x.Status == "failed")))
                    .OrderByDescending(x => x.Item2 + x.Item3 + x.Item4 + x.Item5).ToList();
                Row("Category", "Native", "Shape", "Skipped", "Failed", true);
                foreach (var row in rows) Row(row.Key, row.Item2.ToString(), row.Item3.ToString(), row.Item4.ToString(), row.Item5.ToString(), false);
                if (r.Lost != null && r.Lost.Count > 0)
                {
                    _y += 20; Need(80);
                    _pdf.Text(_bold, 26, Ink, Margin, _y, "Not transferred, by category"); _y += 44;
                    Row("Category", "Count", "", "", "", true);
                    foreach (var g in r.Lost.GroupBy(l => l.Category).OrderByDescending(g => g.Count())) Row(g.Key, g.Count().ToString(), "", "", "", false);
                }
            }

            public void Title(string title, string line)
            {
                _pdf.Text(_bold, 34, Ink, Margin, _y, title); _y += 60;
                _y += _pdf.TextBox(_reg, 20, Mute, Margin, _y, W - 2 * Margin, 2, line) + 24;
            }

            public void Heading(string text) { Need(120); _y += 14; _pdf.Text(_bold, 26, Ink, Margin, _y, text); _y += 44; }

            public void Line(string text) { Need(60); _y += _pdf.TextBox(_reg, 20, Ink, Margin, _y, W - 2 * Margin, 3, text) + 10; }

            /// <summary>A row of boxes with one number each.</summary>
            public void Stats((string Label, int Value, (int, int, int) Color)[] stats)
            {
                double bw = (W - 2 * Margin - (stats.Length - 1) * 16) / stats.Length;
                for (int i = 0; i < stats.Length; i++)
                {
                    double x = Margin + i * (bw + 16);
                    _pdf.Rect(x, _y, bw, 120, null, LineC);
                    _pdf.Text(_bold, 34, stats[i].Color, x + 14, _y + 12, stats[i].Value.ToString());
                    _pdf.TextBox(_reg, 16, Mute, x + 14, _y + 66, bw - 24, 2, stats[i].Label);
                }
                _y += 150;
            }

            void Row(string a, string b, string c, string d, string e, bool head)
            {
                Need(34);
                var f = head ? _bold : _reg;
                double size = head ? 18 : 20;
                var col = head ? Mute : Ink;
                _pdf.Text(f, size, col, Margin, _y, f.Fit(a ?? "", size, 560));
                double x = Margin + 600;
                foreach (var v in new[] { b, c, d, e }) { _pdf.Text(f, size, col, x, _y, v); x += 130; }
                _y += 32;
                _pdf.Line(Margin, _y, W - Margin, _y, LineC);
                _y += 4;
            }

            public void Section(string title, string note)
            {
                NewPage();
                _pdf.Text(_bold, 26, Ink, Margin, _y, title); _y += 44;
                _y += _pdf.TextBox(_reg, 16, Mute, Margin, _y, W - 2 * Margin, 3, note) + 20;
            }

            /// <summary>A large picture across the page with a caption (two per page).</summary>
            public void Figure(Bitmap image, string caption)
            {
                double maxW = W - 2 * Margin, maxH = (H - 80 - Margin) / 2.0 - 70;
                double iw = maxW, ih = maxH;
                if (image != null)
                {
                    double k = Math.Min(maxW / image.Width, maxH / image.Height);
                    iw = image.Width * k; ih = image.Height * k;
                }
                Need(ih + 60);
                _pdf.Text(_bold, 20, Ink, Margin, _y, _bold.Fit(caption, 20, maxW)); _y += 34;
                if (image != null)
                {
                    _pdf.Rect(Margin, _y, iw, ih, null, LineC);
                    _pdf.Image(Jpeg(image), image.Width, image.Height, Margin, _y, iw, ih);
                    image.Dispose();
                }
                _y += ih + 30;
            }

            public void Table(string[] head, double[] widths, IEnumerable<string[]> rows)
            {
                void Line(string[] cells, bool bold)
                {
                    var f = bold ? _bold : _reg; double size = bold ? 17 : 17;
                    var heights = cells.Select((c, k) => f.Wrap(c ?? "", size, widths[k] - 12).Count).ToList();
                    int n = Math.Min(3, heights.Max());
                    double h = n * size * 1.3 + 10;
                    Need(h + 2);
                    double x = Margin;
                    for (int k = 0; k < cells.Length; k++) { _pdf.TextBox(f, size, bold ? Mute : Ink, x, _y + 4, widths[k] - 12, 3, cells[k] ?? ""); x += widths[k]; }
                    _y += h;
                    _pdf.Line(Margin, _y, W - Margin, _y, LineC);
                }
                Line(head, true);
                foreach (var r in rows) Line(r, false);
                _y += 20;
            }

            public void Card(string status, (int, int, int) statusColor, Bitmap image, (string, string)[] fields)
            {
                Need(CardH + 16);
                double top = _y;
                _pdf.Rect(Margin, top, W - 2 * Margin, CardH, null, LineC);
                double bx = Margin + 14, by = top + 14;
                _pdf.Rect(bx, by, Img, Img, null, LineC);
                if (image != null)
                {
                    double k = Math.Min((double)Img / image.Width, (double)Img / image.Height);
                    double iw = image.Width * k, ih = image.Height * k;
                    _pdf.Image(Jpeg(image), image.Width, image.Height, bx + (Img - iw) / 2, by + (Img - ih) / 2, iw, ih);
                    image.Dispose();
                }
                else _pdf.Text(_reg, 16, Mute, bx + 100, by + Img / 2 - 10, "(no picture)");
                double tx = bx + Img + 24;
                double pw = _bold.Measure(status, 18) + 20;
                _pdf.Rect(tx, top + 14, pw, 30, statusColor, null);
                _pdf.Text(_bold, 18, White, tx + 10, top + 18, status);
                double ty = top + 54, vx = tx + 190, vw = W - Margin - 14 - vx;
                foreach (var (label, value) in fields)
                {
                    if (string.IsNullOrEmpty(value)) continue;
                    if (ty > top + CardH - 34) break;
                    int maxLines = Math.Max(1, Math.Min(2, (int)((top + CardH - 10 - ty) / 26)));
                    _pdf.Text(_bold, 18, Mute, tx, ty + 1, label);
                    double h = _pdf.TextBox(_reg, 20, Ink, vx, ty, vw, maxLines, value);
                    ty += Math.Max(30, h + 4);
                }
                _y = top + CardH + 16;
            }

            static byte[] Jpeg(Bitmap b)
            {
                using (var rgb = new Bitmap(b.Width, b.Height, PixelFormat.Format24bppRgb))
                using (var ms = new MemoryStream())
                {
                    using (var g = Graphics.FromImage(rgb)) { g.Clear(Color.White); g.DrawImage(b, 0, 0, b.Width, b.Height); }
                    var enc = ImageCodecInfo.GetImageEncoders().First(c => c.FormatID == ImageFormat.Jpeg.Guid);
                    var p = new EncoderParameters(1);
                    p.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, 85L);
                    rgb.Save(ms, enc, p);
                    return ms.ToArray();
                }
            }
        }
    }

    public static class ReportFiles
    {
        /// <summary>Writes &lt;base&gt;_report.json and &lt;base&gt;_report.pdf. Returns the PDF path (or the JSON path if the PDF failed).</summary>
        public static string Save(string basePath, ImportReport r, ZipArchive zip)
        {
            string dir = Path.GetDirectoryName(basePath), name = Path.GetFileNameWithoutExtension(basePath);
            string json = Path.Combine(dir, name + "_report.json"), pdf = Path.Combine(dir, name + "_report.pdf"), xlsx = Path.Combine(dir, name + "_report.xlsx");
            try { ReportXlsx.Write(xlsx, r); }
            catch (Exception ex) { r.Log.Add("Excel report failed: " + ex.Message); xlsx = null; }
            try { ReportPdf.Write(pdf, r, zip, xlsx == null ? null : Path.GetFileName(xlsx)); }
            catch (Exception ex) { r.Log.Add("PDF report failed: " + ex.Message); pdf = null; }
            Json.WriteFile(json, r);
            return pdf ?? json;
        }
    }
}
