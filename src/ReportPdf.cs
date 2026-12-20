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

namespace RevitBackSave
{
    /// <summary>
    /// Writes the import report as a PDF: one card per element that did not come back as a native
    /// element, and one per item that could not be transferred, each with its picture, location and type.
    /// Text is real PDF text (selectable, sharp at any zoom) in an embedded Windows font; pictures are embedded at full resolution.
    /// </summary>
    public static class ReportPdf
    {
        const double W = PdfDoc.W, H = PdfDoc.H; // A4 layout units (150 dpi)
        const int Margin = 70, CardH = 330, Img = 300;
        const int MaxLostCards = 600;

        public static void Write(string pdfPath, ImportReport r, ZipArchive zip)
        {
            var pdf = new PdfDoc();
            var doc = new Painter(pdf, r);

            doc.Summary();

            var notNative = r.Items.Where(i => i.Status != "native" || i.Category == "Views" && i.Note != null)
                .OrderBy(i => StatusOrder(i.Status)).ThenBy(i => i.Category).ThenBy(i => i.Name).ToList();
            doc.Section("A. Elements and views not fully kept (" + notNative.Count + ")",
                "Elements kept as shapes are in the model with their geometry, materials and parameters, but are no longer families or system elements.");
            foreach (var i in notNative)
                doc.Card(StatusLabel(i.Status), StatusColor(i.Status), Image(zip, i.Image), new[]
                {
                    ("Category", i.Category),
                    ("Family / Type", Join(i.Family, i.Type)),
                    ("Name", i.Name),
                    ("Old ID / New ID", i.SourceId + (i.NewId >= 0 ? " / " + i.NewId : "")),
                    ("Level", i.LevelName),
                    ("Location (mm)", Xyz(i.Center)),
                    ("View", i.View),
                    ("Reason", i.Note),
                });

            var lost = r.Lost ?? new List<LostItem>();
            doc.Section("B. Not transferred (" + lost.Count + ")",
                "2D items, links, groups and unsupported views. The picture is the view that holds the item, with the item in red.");
            foreach (var l in lost.OrderBy(x => x.Category).ThenBy(x => x.View).Take(MaxLostCards))
                doc.Card("Not transferred", (185, 28, 28), Image(zip, l.Image), new[]
                {
                    ("Category", l.Category),
                    ("Family / Type", Join(l.Family, l.Type)),
                    ("Name", l.Name),
                    ("Old ID", l.Id.ToString()),
                    ("View", l.View),
                    ("Level", l.LevelName),
                    ("Location (mm)", Xyz(l.Center)),
                    ("Reason", l.Reason),
                });
            if (lost.Count > MaxLostCards)
                doc.Text($"... and {lost.Count - MaxLostCards} more (see report.json for the full list).");

            doc.Finish();
            pdf.Save(pdfPath);
        }

        static int StatusOrder(string s) => s == "failed" ? 0 : s == "geometry" ? 1 : 2;
        static string StatusLabel(string s) => s == "failed" ? "Not rebuilt" : s == "geometry" ? "Kept as shape" : s == "native" ? "Partly kept" : "Skipped";
        static (int, int, int) StatusColor(string s) => s == "failed" ? (185, 28, 28) : s == "geometry" ? (180, 83, 9) : s == "native" ? (21, 128, 61) : (55, 48, 163);
        static string Join(string a, string b) => string.Join(" : ", new[] { a, b }.Where(x => !string.IsNullOrEmpty(x)));
        static string Xyz(double[] c) => c == null ? null : $"X {c[0] * 304.8:0}   Y {c[1] * 304.8:0}   Z {c[2] * 304.8:0}";

        static Bitmap Image(ZipArchive zip, string entry)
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
                    ms.Position = 0;
                    using (var tmp = new Bitmap(ms)) return Trim(tmp);
                }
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

        class Painter
        {
            readonly PdfDoc _pdf;
            readonly ImportReport _r;
            readonly PdfFont _reg, _bold;
            double _y; int _pageNo;
            static readonly (int, int, int) Ink = (29, 35, 48), Mute = (102, 112, 133), LineC = (228, 231, 236), White = (255, 255, 255);

            public Painter(PdfDoc pdf, ImportReport r)
            {
                _pdf = pdf; _r = r;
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
                _pdf.Text(_reg, 16, Mute, Margin, 30, _reg.Fit("BackSave – Downgrade report  ·  " + _r.SourceFile + "  ·  Revit " + _r.SourceRevitVersion + " → " + _r.TargetRevitVersion, 16, W - 2 * Margin - 120));
                _pdf.Text(_reg, 16, Mute, W - Margin - 80, 30, "Page " + _pageNo);
                _y = 80;
            }

            void Need(double h) { if (_y + h > H - Margin) NewPage(); }

            public void Summary()
            {
                _pdf.Text(_bold, 34, Ink, Margin, _y, "Revit downgrade report"); _y += 60;
                _y += _pdf.TextBox(_reg, 20, Mute, Margin, _y, W - 2 * Margin, 2, $"{_r.SourceFile}   ·   Revit {_r.SourceRevitVersion} → {_r.TargetRevitVersion}   ·   {_r.ImportedAt}") + 24;
                var stats = new[]
                {
                    ("Rebuilt natively", _r.Native, (22, 163, 74)),
                    ("Kept as shapes", _r.Geometry, (180, 83, 9)),
                    ("Skipped", _r.Skipped, (55, 48, 163)),
                    ("Not rebuilt", _r.Failed, (185, 28, 28)),
                    ("Not transferred (2D, links...)", _r.Lost?.Count ?? 0, (185, 28, 28)),
                };
                double bw = (W - 2 * Margin - 4 * 16) / 5.0;
                for (int i = 0; i < stats.Length; i++)
                {
                    double x = Margin + i * (bw + 16);
                    _pdf.Rect(x, _y, bw, 120, null, LineC);
                    _pdf.Text(_bold, 34, stats[i].Item3, x + 14, _y + 12, stats[i].Item2.ToString());
                    _pdf.TextBox(_reg, 16, Mute, x + 14, _y + 66, bw - 24, 2, stats[i].Item1);
                }
                _y += 150;
                _pdf.Text(_reg, 20, Ink, Margin, _y, $"Parameter values written: {_r.ParamsSet}   ·   not written: {_r.ParamsFailed}"); _y += 50;

                _pdf.Text(_bold, 26, Ink, Margin, _y, "By category"); _y += 44;
                var rows = _r.Items.GroupBy(i => i.Category ?? "")
                    .Select(g => (g.Key, g.Count(x => x.Status == "native"), g.Count(x => x.Status == "geometry"), g.Count(x => x.Status == "skipped"), g.Count(x => x.Status == "failed")))
                    .OrderByDescending(x => x.Item2 + x.Item3 + x.Item4 + x.Item5).ToList();
                Row("Category", "Native", "Shape", "Skipped", "Failed", true);
                foreach (var row in rows) Row(row.Key, row.Item2.ToString(), row.Item3.ToString(), row.Item4.ToString(), row.Item5.ToString(), false);
                if (_r.Lost != null && _r.Lost.Count > 0)
                {
                    _y += 20; Need(80);
                    _pdf.Text(_bold, 26, Ink, Margin, _y, "Not transferred, by category"); _y += 44;
                    Row("Category", "Count", "", "", "", true);
                    foreach (var g in _r.Lost.GroupBy(l => l.Category).OrderByDescending(g => g.Count())) Row(g.Key, g.Count().ToString(), "", "", "", false);
                }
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

            public void Text(string t) { Need(40); _pdf.Text(_reg, 20, Ink, Margin, _y, t); _y += 40; }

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

            public void Finish() { }
        }
    }

    public static class ReportFiles
    {
        /// <summary>Writes &lt;base&gt;_report.json and &lt;base&gt;_report.pdf. Returns the PDF path (or the JSON path if the PDF failed).</summary>
        public static string Save(string basePath, ImportReport r, ZipArchive zip)
        {
            string dir = Path.GetDirectoryName(basePath), name = Path.GetFileNameWithoutExtension(basePath);
            string json = Path.Combine(dir, name + "_report.json"), pdf = Path.Combine(dir, name + "_report.pdf");
            try { ReportPdf.Write(pdf, r, zip); }
            catch (Exception ex) { r.Log.Add("PDF report failed: " + ex.Message); pdf = null; }
            Json.WriteFile(json, r);
            return pdf ?? json;
        }
    }
}
