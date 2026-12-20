using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;

namespace RevitBackSave
{
    /// <summary>
    /// Small vector PDF writer: real (selectable, searchable) text with an embedded TrueType font,
    /// lines, rectangles and JPEG pictures. Layout units are pixels of an A4 page at 150 dpi
    /// (1240 x 1754, y downwards); they are scaled to PDF points when written.
    /// </summary>
    public class PdfDoc
    {
        public const double W = 1240, H = 1754;
        const double K = 72.0 / 150.0; // px -> pt

        readonly List<StringBuilder> _pages = new List<StringBuilder>();
        readonly List<(byte[] Jpeg, int W, int H)> _images = new List<(byte[], int, int)>();
        readonly List<PdfFont> _fonts = new List<PdfFont>();
        StringBuilder _cur;

        public PdfFont AddFont(string ttfPath) { var f = new PdfFont(File.ReadAllBytes(ttfPath), "F" + (_fonts.Count + 1)); _fonts.Add(f); return f; }
        public int PageCount => _pages.Count;

        public void NewPage()
        {
            _cur = new StringBuilder();
            // y-down pixel space
            _cur.Append(F(K)).Append(" 0 0 ").Append(F(-K)).Append(" 0 ").Append(F(H * K)).Append(" cm\n");
            _pages.Add(_cur);
        }

        static string F(double v) => v.ToString("0.###", CultureInfo.InvariantCulture);
        static string Rgb((int r, int g, int b) c) => F(c.r / 255.0) + " " + F(c.g / 255.0) + " " + F(c.b / 255.0);

        public void Text(PdfFont font, double size, (int, int, int) color, double x, double top, string s)
        {
            if (string.IsNullOrEmpty(s)) return;
            double baseline = top + size * font.Ascent;
            _cur.Append("BT ").Append(Rgb(color)).Append(" rg /").Append(font.Name).Append(' ').Append(F(size)).Append(" Tf 1 0 0 -1 ")
                .Append(F(x)).Append(' ').Append(F(baseline)).Append(" Tm <").Append(font.Encode(s)).Append("> Tj ET\n");
        }

        /// <summary>Word-wrapped text in a box; returns the height used.</summary>
        public double TextBox(PdfFont font, double size, (int, int, int) color, double x, double top, double width, int maxLines, string s)
        {
            var lines = font.Wrap(s, size, width);
            if (lines.Count > maxLines)
            {
                lines = lines.Take(maxLines).ToList();
                lines[maxLines - 1] = font.Fit(lines[maxLines - 1] + "…", size, width);
            }
            double lh = size * 1.3;
            for (int i = 0; i < lines.Count; i++) Text(font, size, color, x, top + i * lh, lines[i]);
            return lines.Count * lh;
        }

        public void Rect(double x, double y, double w, double h, (int, int, int)? fill, (int, int, int)? stroke, double lineWidth = 2)
        {
            if (fill != null) _cur.Append(Rgb(fill.Value)).Append(" rg ");
            if (stroke != null) _cur.Append(Rgb(stroke.Value)).Append(" RG ").Append(F(lineWidth)).Append(" w ");
            _cur.Append(F(x)).Append(' ').Append(F(y)).Append(' ').Append(F(w)).Append(' ').Append(F(h)).Append(" re ")
                .Append(fill != null && stroke != null ? "B" : fill != null ? "f" : "S").Append('\n');
        }

        public void Line(double x1, double y1, double x2, double y2, (int, int, int) color, double lineWidth = 2)
        {
            _cur.Append(Rgb(color)).Append(" RG ").Append(F(lineWidth)).Append(" w ")
                .Append(F(x1)).Append(' ').Append(F(y1)).Append(" m ").Append(F(x2)).Append(' ').Append(F(y2)).Append(" l S\n");
        }

        /// <summary>Draws a JPEG (at its own full resolution) into the box (x, y, w, h).</summary>
        public void Image(byte[] jpeg, int pixW, int pixH, double x, double y, double w, double h)
        {
            _images.Add((jpeg, pixW, pixH));
            int n = _images.Count;
            _cur.Append("q ").Append(F(w)).Append(" 0 0 ").Append(F(-h)).Append(' ').Append(F(x)).Append(' ').Append(F(y + h)).Append(" cm /Im").Append(n).Append(" Do Q\n");
        }

        public void Save(string path)
        {
            using (var fs = File.Create(path))
            {
                var offsets = new List<long>();
                int next = 0;
                int Reserve() => ++next;
                void Raw(string s) { var b = Encoding.ASCII.GetBytes(s); fs.Write(b, 0, b.Length); }
                void Obj(int n) { while (offsets.Count < n) offsets.Add(0); offsets[n - 1] = fs.Position; Raw(n + " 0 obj\n"); }
                void Stream(int n, string dict, byte[] data) { Obj(n); Raw("<< " + dict + " /Length " + data.Length + " >>\nstream\n"); fs.Write(data, 0, data.Length); Raw("\nendstream\nendobj\n"); }

                Raw("%PDF-1.4\n%");
                fs.Write(new byte[] { 0xE2, 0xE3, 0xCF, 0xD3, 0x0A }, 0, 5);
                int catalog = Reserve(), pagesId = Reserve();
                var fontIds = _fonts.Select(_ => Reserve()).ToList();
                var imgIds = _images.Select(_ => Reserve()).ToList();
                var pageIds = _pages.Select(_ => (Reserve(), Reserve())).ToList();

                Obj(catalog); Raw("<< /Type /Catalog /Pages " + pagesId + " 0 R >>\nendobj\n");
                Obj(pagesId); Raw("<< /Type /Pages /Count " + _pages.Count + " /Kids [" + string.Join(" ", pageIds.Select(p => p.Item1 + " 0 R")) + "] >>\nendobj\n");

                for (int i = 0; i < _fonts.Count; i++)
                {
                    var f = _fonts[i];
                    int desc = Reserve(), cid = Reserve(), file = Reserve(), tou = Reserve();
                    Obj(fontIds[i]);
                    Raw($"<< /Type /Font /Subtype /Type0 /BaseFont /{f.PsName} /Encoding /Identity-H /DescendantFonts [{cid} 0 R] /ToUnicode {tou} 0 R >>\nendobj\n");
                    Obj(cid);
                    Raw($"<< /Type /Font /Subtype /CIDFontType2 /BaseFont /{f.PsName} /CIDSystemInfo << /Registry (Adobe) /Ordering (Identity) /Supplement 0 >> /FontDescriptor {desc} 0 R /CIDToGIDMap /Identity /DW 500 /W [{f.WidthsArray()}] >>\nendobj\n");
                    Obj(desc);
                    Raw($"<< /Type /FontDescriptor /FontName /{f.PsName} /Flags 32 /FontBBox [-1000 -300 2000 1100] /ItalicAngle 0 /Ascent {F(f.Ascent * 1000)} /Descent {F(-f.Descent * 1000)} /CapHeight 700 /StemV 80 /FontFile2 {file} 0 R >>\nendobj\n");
                    Stream(file, "/Filter /FlateDecode /Length1 " + f.Data.Length, Zlib(f.Data));
                    Stream(tou, "/Filter /FlateDecode", Zlib(Encoding.ASCII.GetBytes(f.ToUnicodeCMap())));
                }
                for (int i = 0; i < _images.Count; i++)
                {
                    var im = _images[i];
                    Stream(imgIds[i], $"/Type /XObject /Subtype /Image /Width {im.W} /Height {im.H} /ColorSpace /DeviceRGB /BitsPerComponent 8 /Filter /DCTDecode", im.Jpeg);
                }
                string fontRes = string.Join(" ", _fonts.Select((f, i) => "/" + f.Name + " " + fontIds[i] + " 0 R"));
                for (int i = 0; i < _pages.Count; i++)
                {
                    var content = _pages[i].ToString();
                    var used = new List<string>();
                    for (int k = 0; k < _images.Count; k++) if (content.Contains("/Im" + (k + 1) + " Do")) used.Add("/Im" + (k + 1) + " " + imgIds[k] + " 0 R");
                    Obj(pageIds[i].Item1);
                    Raw($"<< /Type /Page /Parent {pagesId} 0 R /MediaBox [0 0 {F(W * K)} {F(H * K)}] /Resources << /Font << {fontRes} >> /XObject << {string.Join(" ", used)} >> >> /Contents {pageIds[i].Item2} 0 R >>\nendobj\n");
                    Stream(pageIds[i].Item2, "/Filter /FlateDecode", Zlib(Encoding.ASCII.GetBytes(content)));
                }
                long xref = fs.Position;
                Raw("xref\n0 " + (offsets.Count + 1) + "\n0000000000 65535 f \n");
                foreach (var o in offsets) Raw(o.ToString("D10") + " 00000 n \n");
                Raw("trailer\n<< /Size " + (offsets.Count + 1) + " /Root " + catalog + " 0 R >>\nstartxref\n" + xref + "\n%%EOF\n");
            }
        }

        static byte[] Zlib(byte[] data)
        {
            using (var ms = new MemoryStream())
            {
                ms.WriteByte(0x78); ms.WriteByte(0x9C);
                using (var d = new DeflateStream(ms, CompressionLevel.Optimal, true)) d.Write(data, 0, data.Length);
                uint a = 1, b = 0;
                foreach (var x in data) { a = (a + x) % 65521; b = (b + a) % 65521; }
                uint ad = (b << 16) | a;
                ms.WriteByte((byte)(ad >> 24)); ms.WriteByte((byte)(ad >> 16)); ms.WriteByte((byte)(ad >> 8)); ms.WriteByte((byte)ad);
                return ms.ToArray();
            }
        }
    }

    /// <summary>A TrueType font embedded whole, addressed by glyph id (Identity-H).</summary>
    public class PdfFont
    {
        public readonly string Name, PsName;
        public readonly byte[] Data;
        public readonly double Ascent, Descent;
        readonly int _upem;
        readonly ushort[] _adv;
        readonly Dictionary<int, ushort> _cmap = new Dictionary<int, ushort>();
        readonly SortedDictionary<ushort, int> _used = new SortedDictionary<ushort, int>();

        public PdfFont(byte[] ttf, string name)
        {
            Data = ttf; Name = name;
            var t = new Dictionary<string, int>();
            int n = U16(4);
            for (int i = 0; i < n; i++) t[Encoding.ASCII.GetString(ttf, 12 + i * 16, 4)] = (int)U32(12 + i * 16 + 8);
            _upem = U16(t["head"] + 18);
            int hhea = t["hhea"];
            Ascent = (short)U16(hhea + 4) / (double)_upem;
            Descent = -(short)U16(hhea + 6) / (double)_upem;
            int nh = U16(hhea + 34), ng = U16(t["maxp"] + 4);
            _adv = new ushort[ng];
            for (int g = 0; g < ng; g++) _adv[g] = (ushort)U16(t["hmtx"] + 4 * Math.Min(g, nh - 1));
            ReadCmap(t["cmap"]);
            PsName = "BackSave" + name;
        }

        int U16(int o) => (Data[o] << 8) | Data[o + 1];
        uint U32(int o) => ((uint)Data[o] << 24) | ((uint)Data[o + 1] << 16) | ((uint)Data[o + 2] << 8) | Data[o + 3];

        void ReadCmap(int cm)
        {
            int n = U16(cm + 2), best = -1, bestFmt = 0;
            for (int i = 0; i < n; i++)
            {
                int pid = U16(cm + 4 + i * 8), eid = U16(cm + 6 + i * 8);
                int off = cm + (int)U32(cm + 8 + i * 8), fmt = U16(off);
                if (pid == 3 && eid == 10 && fmt == 12) { best = off; bestFmt = 12; }
                else if (pid == 3 && eid == 1 && fmt == 4 && bestFmt != 12) { best = off; bestFmt = 4; }
            }
            if (best < 0) throw new InvalidDataException("font has no Unicode cmap");
            if (bestFmt == 12)
            {
                uint groups = U32(best + 12);
                for (int i = 0; i < groups; i++)
                {
                    int o = best + 16 + i * 12;
                    uint s = U32(o), e = U32(o + 4), g = U32(o + 8);
                    for (uint c = s; c <= e && c < 0x30000; c++) _cmap[(int)c] = (ushort)(g + c - s);
                }
                return;
            }
            int seg = U16(best + 6) / 2;
            int ends = best + 14, starts = ends + seg * 2 + 2, deltas = starts + seg * 2, ranges = deltas + seg * 2;
            for (int i = 0; i < seg; i++)
            {
                int e = U16(ends + i * 2), s = U16(starts + i * 2), d = U16(deltas + i * 2), ro = U16(ranges + i * 2);
                for (int c = s; c <= e && c != 0xFFFF; c++)
                {
                    int g;
                    if (ro == 0) g = (c + d) & 0xFFFF;
                    else
                    {
                        int gi = ranges + i * 2 + ro + (c - s) * 2;
                        g = U16(gi); if (g != 0) g = (g + d) & 0xFFFF;
                    }
                    if (g != 0) _cmap[c] = (ushort)g;
                }
            }
        }

        IEnumerable<int> Codepoints(string s)
        {
            s = s.Normalize(NormalizationForm.FormC);
            for (int i = 0; i < s.Length; i++)
            {
                int c = s[i];
                if (char.IsHighSurrogate(s[i]) && i + 1 < s.Length) { c = char.ConvertToUtf32(s[i], s[i + 1]); i++; }
                if (c == '\t') c = ' ';
                if (c < 32) continue;
                yield return c;
            }
        }

        ushort Glyph(int c) => _cmap.TryGetValue(c, out var g) ? g : _cmap.TryGetValue('?', out var q) ? q : (ushort)0;

        public string Encode(string s)
        {
            var sb = new StringBuilder();
            foreach (var c in Codepoints(s))
            {
                var g = Glyph(c);
                if (!_used.ContainsKey(g)) _used[g] = _cmap.ContainsKey(c) ? c : '?';
                sb.Append(g.ToString("X4"));
            }
            return sb.ToString();
        }

        public double Measure(string s, double size) => Codepoints(s).Sum(c => (double)_adv[Math.Min(Glyph(c), _adv.Length - 1)]) * size / _upem;

        public List<string> Wrap(string s, double size, double width)
        {
            var lines = new List<string>();
            foreach (var para in (s ?? "").Replace("\r", "").Split('\n'))
            {
                var line = "";
                foreach (var word in para.Split(' '))
                {
                    var tryLine = line.Length == 0 ? word : line + " " + word;
                    if (Measure(tryLine, size) <= width) { line = tryLine; continue; }
                    if (line.Length > 0) lines.Add(line);
                    line = word;
                    while (Measure(line, size) > width && line.Length > 1)
                    {   // a single word longer than the line (IDs, paths): break it
                        int k = line.Length - 1;
                        while (k > 1 && Measure(line.Substring(0, k), size) > width) k--;
                        lines.Add(line.Substring(0, k)); line = line.Substring(k);
                    }
                }
                lines.Add(line);
            }
            return lines;
        }

        public string Fit(string s, double size, double width)
        {
            if (Measure(s, size) <= width) return s;
            while (s.Length > 2 && Measure(s + "…", size) > width) s = s.Substring(0, s.Length - 2) + "…";
            return s;
        }

        public string WidthsArray()
        {
            var sb = new StringBuilder();
            foreach (var g in _used.Keys) sb.Append(g).Append(" [").Append((int)Math.Round(_adv[Math.Min(g, _adv.Length - 1)] * 1000.0 / _upem)).Append("] ");
            return sb.ToString();
        }

        public string ToUnicodeCMap()
        {
            var sb = new StringBuilder();
            sb.Append("/CIDInit /ProcSet findresource begin\n12 dict begin\nbegincmap\n/CIDSystemInfo << /Registry (Adobe) /Ordering (UCS) /Supplement 0 >> def\n/CMapName /Adobe-Identity-UCS def\n/CMapType 2 def\n1 begincodespacerange\n<0000> <FFFF>\nendcodespacerange\n");
            var items = _used.ToList();
            for (int i = 0; i < items.Count; i += 100)
            {
                var chunk = items.Skip(i).Take(100).ToList();
                sb.Append(chunk.Count).Append(" beginbfchar\n");
                foreach (var kv in chunk)
                {
                    var u = char.ConvertFromUtf32(kv.Value);
                    sb.Append('<').Append(kv.Key.ToString("X4")).Append("> <");
                    foreach (var ch in u) sb.Append(((int)ch).ToString("X4"));
                    sb.Append(">\n");
                }
                sb.Append("endbfchar\n");
            }
            sb.Append("endcmap\nCMapName currentdict /CMap defineresource pop\nend\nend\n");
            return sb.ToString();
        }
    }
}
