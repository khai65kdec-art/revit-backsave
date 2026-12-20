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
    /// Pages are drawn with GDI+ (so Vietnamese text renders with the system fonts) and embedded as JPEG.
    /// </summary>
    public static class ReportPdf
    {
        const int W = 1240, H = 1754;            // A4 at 150 dpi
        const int Margin = 70, CardH = 330, Img = 300;
        const int MaxLostCards = 600;

        public static void Write(string pdfPath, ImportReport r, ZipArchive zip)
        {
            var pages = new List<byte[]>();
            var doc = new Painter(pages, r);

            doc.Summary();

            var notNative = r.Items.Where(i => i.Status != "native")
                .OrderBy(i => StatusOrder(i.Status)).ThenBy(i => i.Category).ThenBy(i => i.Name).ToList();
            doc.Section("A. Đối tượng không dựng lại được dạng gốc (" + notNative.Count + ")",
                "Đối tượng 'hình khối' vẫn có trong file với đúng hình dạng, vật liệu và thông số, nhưng không còn là family/đối tượng hệ thống gốc.");
            foreach (var i in notNative)
                doc.Card(StatusLabel(i.Status), StatusColor(i.Status), Image(zip, i.Image), new[]
                {
                    ("Category", i.Category),
                    ("Family / Type", Join(i.Family, i.Type)),
                    ("Tên", i.Name),
                    ("ID gốc / ID mới", i.SourceId + (i.NewId >= 0 ? " / " + i.NewId : "")),
                    ("Level", i.LevelName),
                    ("Vị trí (mm)", Xyz(i.Center)),
                    ("Lý do", i.Note),
                });

            var lost = r.Lost ?? new List<LostItem>();
            doc.Section("B. Không chuyển được (" + lost.Count + ")",
                "Đối tượng 2D, link, nhóm và các view chưa hỗ trợ. Ảnh là view chứa đối tượng đó.");
            foreach (var l in lost.OrderBy(x => x.Category).ThenBy(x => x.View).Take(MaxLostCards))
                doc.Card("Không chuyển", Color.FromArgb(185, 28, 28), Image(zip, l.Image), new[]
                {
                    ("Category", l.Category),
                    ("Family / Type", Join(l.Family, l.Type)),
                    ("Tên", l.Name),
                    ("ID gốc", l.Id.ToString()),
                    ("View", l.View),
                    ("Level", l.LevelName),
                    ("Vị trí (mm)", Xyz(l.Center)),
                    ("Lý do", l.Reason),
                });
            if (lost.Count > MaxLostCards)
                doc.Text($"... và {lost.Count - MaxLostCards} mục nữa (xem đầy đủ trong file report.json).");

            doc.Finish();
            PdfWriter.Write(pdfPath, pages);
        }

        static int StatusOrder(string s) => s == "failed" ? 0 : s == "geometry" ? 1 : 2;
        static string StatusLabel(string s) => s == "failed" ? "Không dựng được" : s == "geometry" ? "Giữ dạng hình khối" : "Bỏ qua";
        static Color StatusColor(string s) => s == "failed" ? Color.FromArgb(185, 28, 28) : s == "geometry" ? Color.FromArgb(180, 83, 9) : Color.FromArgb(55, 48, 163);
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
            readonly List<byte[]> _pages;
            readonly ImportReport _r;
            Bitmap _bmp; Graphics _g; int _y; int _pageNo;
            readonly Font _title = new Font("Segoe UI", 26, FontStyle.Bold, GraphicsUnit.Pixel);
            readonly Font _h = new Font("Segoe UI", 34, FontStyle.Bold, GraphicsUnit.Pixel);
            readonly Font _h2 = new Font("Segoe UI", 26, FontStyle.Bold, GraphicsUnit.Pixel);
            readonly Font _body = new Font("Segoe UI", 20, FontStyle.Regular, GraphicsUnit.Pixel);
            readonly Font _label = new Font("Segoe UI", 18, FontStyle.Bold, GraphicsUnit.Pixel);
            readonly Font _small = new Font("Segoe UI", 16, FontStyle.Regular, GraphicsUnit.Pixel);
            readonly Brush _ink = new SolidBrush(Color.FromArgb(29, 35, 48));
            readonly Brush _mute = new SolidBrush(Color.FromArgb(102, 112, 133));
            readonly Pen _line = new Pen(Color.FromArgb(228, 231, 236), 2);

            public Painter(List<byte[]> pages, ImportReport r) { _pages = pages; _r = r; NewPage(); }

            void NewPage()
            {
                if (_g != null) Flush();
                _bmp = new Bitmap(W, H);
                _g = Graphics.FromImage(_bmp);
                _g.Clear(Color.White);
                _g.SmoothingMode = SmoothingMode.AntiAlias;
                _g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                _g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                _pageNo++;
                _g.DrawString("BackSave – Báo cáo hạ version  ·  " + _r.SourceFile + "  ·  Revit " + _r.SourceRevitVersion + " → " + _r.TargetRevitVersion,
                    _small, _mute, Margin, 30);
                _g.DrawString("Trang " + _pageNo, _small, _mute, W - Margin - 90, 30);
                _y = 80;
            }

            void Flush()
            {
                using (var ms = new MemoryStream())
                {
                    var enc = ImageCodecInfo.GetImageEncoders().First(c => c.FormatID == ImageFormat.Jpeg.Guid);
                    var p = new EncoderParameters(1);
                    p.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, 72L);
                    _bmp.Save(ms, enc, p);
                    _pages.Add(ms.ToArray());
                }
                _g.Dispose(); _bmp.Dispose(); _g = null;
            }

            void Need(int h) { if (_y + h > H - Margin) NewPage(); }

            public void Summary()
            {
                _g.DrawString("Báo cáo hạ version Revit", _h, _ink, Margin, _y); _y += 60;
                _g.DrawString($"{_r.SourceFile}   ·   Revit {_r.SourceRevitVersion} → {_r.TargetRevitVersion}   ·   {_r.ImportedAt}", _body, _mute, Margin, _y); _y += 50;
                var stats = new[]
                {
                    ("Dựng lại dạng gốc", _r.Native, Color.FromArgb(22, 163, 74)),
                    ("Giữ dạng hình khối", _r.Geometry, Color.FromArgb(180, 83, 9)),
                    ("Bỏ qua", _r.Skipped, Color.FromArgb(55, 48, 163)),
                    ("Không dựng được", _r.Failed, Color.FromArgb(185, 28, 28)),
                    ("Không chuyển (2D, link...)", _r.Lost?.Count ?? 0, Color.FromArgb(185, 28, 28)),
                };
                int bw = (W - 2 * Margin - 4 * 16) / 5;
                for (int i = 0; i < stats.Length; i++)
                {
                    int x = Margin + i * (bw + 16);
                    _g.DrawRectangle(_line, x, _y, bw, 120);
                    using (var b = new SolidBrush(stats[i].Item3)) _g.DrawString(stats[i].Item2.ToString(), _h, b, x + 14, _y + 12);
                    _g.DrawString(stats[i].Item1, _small, _mute, new RectangleF(x + 14, _y + 66, bw - 20, 50));
                }
                _y += 150;
                _g.DrawString($"Thông số đã ghi: {_r.ParamsSet}   ·   không ghi được: {_r.ParamsFailed}", _body, _ink, Margin, _y); _y += 50;

                _g.DrawString("Theo category", _h2, _ink, Margin, _y); _y += 44;
                var rows = _r.Items.GroupBy(i => i.Category ?? "")
                    .Select(g => (g.Key, g.Count(x => x.Status == "native"), g.Count(x => x.Status == "geometry"), g.Count(x => x.Status == "skipped"), g.Count(x => x.Status == "failed")))
                    .OrderByDescending(x => x.Item2 + x.Item3 + x.Item4 + x.Item5).ToList();
                Row("Category", "Gốc", "Hình khối", "Bỏ qua", "Lỗi", true);
                foreach (var row in rows) Row(row.Key, row.Item2.ToString(), row.Item3.ToString(), row.Item4.ToString(), row.Item5.ToString(), false);
                if (_r.Lost != null && _r.Lost.Count > 0)
                {
                    _y += 20; Need(80);
                    _g.DrawString("Không chuyển được, theo category", _h2, _ink, Margin, _y); _y += 44;
                    Row("Category", "Số lượng", "", "", "", true);
                    foreach (var g in _r.Lost.GroupBy(l => l.Category).OrderByDescending(g => g.Count())) Row(g.Key, g.Count().ToString(), "", "", "", false);
                }
            }

            void Row(string a, string b, string c, string d, string e, bool head)
            {
                Need(34);
                var f = head ? _label : _body;
                var br = head ? _mute : _ink;
                _g.DrawString(a, f, br, new RectangleF(Margin, _y, 560, 30));
                int x = Margin + 600;
                foreach (var v in new[] { b, c, d, e }) { _g.DrawString(v, f, br, x, _y); x += 130; }
                _y += 32;
                _g.DrawLine(_line, Margin, _y, W - Margin, _y);
                _y += 4;
            }

            public void Section(string title, string note)
            {
                NewPage();
                _g.DrawString(title, _h2, _ink, Margin, _y); _y += 44;
                _g.DrawString(note, _small, _mute, new RectangleF(Margin, _y, W - 2 * Margin, 50)); _y += 56;
            }

            public void Text(string t) { Need(40); _g.DrawString(t, _body, _ink, Margin, _y); _y += 40; }

            public void Card(string status, Color statusColor, Bitmap image, (string, string)[] fields)
            {
                Need(CardH + 16);
                int top = _y;
                _g.DrawRectangle(_line, Margin, top, W - 2 * Margin, CardH);
                // picture
                var box = new Rectangle(Margin + 14, top + 14, Img, Img);
                _g.DrawRectangle(_line, box);
                if (image != null)
                {
                    double k = Math.Min((double)Img / image.Width, (double)Img / image.Height);
                    int iw = (int)(image.Width * k), ih = (int)(image.Height * k);
                    _g.DrawImage(image, box.X + (Img - iw) / 2, box.Y + (Img - ih) / 2, iw, ih);
                    image.Dispose();
                }
                else _g.DrawString("(không có ảnh)", _small, _mute, box.X + 70, box.Y + Img / 2 - 10);
                // status pill
                int tx = box.Right + 24;
                var size = _g.MeasureString(status, _label);
                using (var b = new SolidBrush(statusColor))
                {
                    _g.FillRectangle(b, tx, top + 14, size.Width + 20, 30);
                    _g.DrawString(status, _label, Brushes.White, tx + 10, top + 17);
                }
                int ty = top + 54;
                foreach (var (label, value) in fields)
                {
                    if (string.IsNullOrEmpty(value)) continue;
                    _g.DrawString(label, _label, _mute, tx, ty);
                    var rect = new RectangleF(tx + 190, ty - 1, W - Margin - 14 - (tx + 190), 60);
                    var h = Math.Min(60, _g.MeasureString(value, _body, (int)rect.Width).Height);
                    _g.DrawString(value, _body, _ink, rect);
                    ty += (int)Math.Max(30, h + 4);
                    if (ty > top + CardH - 30) break;
                }
                _y = top + CardH + 16;
            }

            public void Finish() { Flush(); }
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
