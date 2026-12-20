using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace RevitBackSave
{
    /// <summary>Minimal PDF writer: one full-page JPEG per page.</summary>
    public static class PdfWriter
    {
        public static void Write(string path, List<byte[]> jpegPages)
        {
            const double pw = 595.28, ph = 841.89; // A4 in points
            using (var fs = File.Create(path))
            {
                var offsets = new List<long>();
                void Raw(string s) { var b = Encoding.ASCII.GetBytes(s); fs.Write(b, 0, b.Length); }
                void Obj(int n) { while (offsets.Count < n) offsets.Add(0); offsets[n - 1] = fs.Position; Raw(n + " 0 obj\n"); }

                int count = jpegPages.Count;
                // object numbers: 1 catalog, 2 pages, then per page: page, content, image
                Raw("%PDF-1.4\n%");
                fs.Write(new byte[] { 0xE2, 0xE3, 0xCF, 0xD3, 0x0A }, 0, 5);
                Obj(1); Raw("<< /Type /Catalog /Pages 2 0 R >>\nendobj\n");
                Obj(2);
                Raw("<< /Type /Pages /Count " + count + " /Kids [" + string.Join(" ", Enumerable.Range(0, count).Select(i => (3 + i * 3) + " 0 R")) + "] >>\nendobj\n");
                for (int i = 0; i < count; i++)
                {
                    int p = 3 + i * 3, c = p + 1, im = p + 2;
                    Obj(p);
                    Raw($"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 {pw:0.##} {ph:0.##}] /Resources << /XObject << /Im0 {im} 0 R >> >> /Contents {c} 0 R >>\nendobj\n".Replace(',', '.'));
                    string content = $"q {pw:0.##} 0 0 {ph:0.##} 0 0 cm /Im0 Do Q".Replace(',', '.');
                    Obj(c); Raw("<< /Length " + content.Length + " >>\nstream\n" + content + "\nendstream\nendobj\n");
                    Obj(im);
                    Raw("<< /Type /XObject /Subtype /Image /Width 1240 /Height 1754 /ColorSpace /DeviceRGB /BitsPerComponent 8 /Filter /DCTDecode /Length " + jpegPages[i].Length + " >>\nstream\n");
                    fs.Write(jpegPages[i], 0, jpegPages[i].Length);
                    Raw("\nendstream\nendobj\n");
                }
                long xref = fs.Position;
                Raw("xref\n0 " + (offsets.Count + 1) + "\n0000000000 65535 f \n");
                foreach (var o in offsets) Raw(o.ToString("D10") + " 00000 n \n");
                Raw("trailer\n<< /Size " + (offsets.Count + 1) + " /Root 1 0 R >>\nstartxref\n" + xref + "\n%%EOF\n");
            }
        }
    }
}
