using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security;
using System.Text;

namespace RevitBackVer
{
    /// <summary>
    /// Writes the full per-element list as an Excel workbook (no Excel needed): one sheet for every
    /// element and view, one for items that could not be transferred. Header row frozen, filters on.
    /// </summary>
    public static class ReportXlsx
    {
        public static void Write(string path, ImportReport r)
        {
            var items = new List<object[]>();
            foreach (var i in r.Items.OrderBy(i => Order(i.Status)).ThenBy(i => i.Category).ThenBy(i => i.Family).ThenBy(i => i.Type))
                items.Add(new object[] { Label(i.Status), i.Category, i.Family, i.Type, i.Name, i.SourceId, i.NewId >= 0 ? (object)i.NewId : null, i.LevelName, i.View,
                    Mm(i.Center, 0), Mm(i.Center, 1), Mm(i.Center, 2), i.Note });
            var lost = new List<object[]>();
            foreach (var l in (r.Lost ?? new List<LostItem>()).OrderBy(l => l.Category).ThenBy(l => l.Family).ThenBy(l => l.Type))
                lost.Add(new object[] { l.Category, l.Family, l.Type, l.Name, l.Id, l.LevelName, l.View, Mm(l.Center, 0), Mm(l.Center, 1), Mm(l.Center, 2), l.Reason });

            var sheets = new List<(string Name, string[] Head, double[] Widths, List<object[]> Rows)>
            {
                ("Elements", new[] { "Result", "Category", "Family", "Type", "Name", "Old ID", "New ID", "Level", "View", "X (mm)", "Y (mm)", "Z (mm)", "Reason" },
                    new double[] { 16, 22, 28, 28, 28, 11, 11, 14, 22, 10, 10, 10, 60 }, items),
                ("Not transferred", new[] { "Category", "Family", "Type", "Name", "Old ID", "Level", "View", "X (mm)", "Y (mm)", "Z (mm)", "Reason" },
                    new double[] { 22, 28, 28, 28, 11, 14, 22, 10, 10, 10, 60 }, lost),
            };
            WriteBook(path, sheets);
        }

        /// <summary>Writes sheets with a frozen header row, filters and column widths.</summary>
        internal static void WriteBook(string path, List<(string Name, string[] Head, double[] Widths, List<object[]> Rows)> sheets)
        {
            if (File.Exists(path)) File.Delete(path);
            using (var fs = File.Create(path))
            using (var z = new ZipArchive(fs, ZipArchiveMode.Create))
            {
                void Put(string name, string xml)
                {
                    using (var w = new StreamWriter(z.CreateEntry(name, CompressionLevel.Optimal).Open(), new UTF8Encoding(false))) w.Write(xml);
                }
                Put("[Content_Types].xml", "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?><Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\">" +
                    "<Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/><Default Extension=\"xml\" ContentType=\"application/xml\"/>" +
                    "<Override PartName=\"/xl/workbook.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml\"/>" +
                    "<Override PartName=\"/xl/styles.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.styles+xml\"/>" +
                    string.Concat(sheets.Select((s, i) => $"<Override PartName=\"/xl/worksheets/sheet{i + 1}.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml\"/>")) +
                    "</Types>");
                Put("_rels/.rels", "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?><Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">" +
                    "<Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument\" Target=\"xl/workbook.xml\"/></Relationships>");
                Put("xl/workbook.xml", "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?><workbook xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\" xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\"><sheets>" +
                    string.Concat(sheets.Select((s, i) => $"<sheet name=\"{s.Name}\" sheetId=\"{i + 1}\" r:id=\"rId{i + 1}\"/>")) + "</sheets><definedNames>" +
                    string.Concat(sheets.Select((s, i) => $"<definedName name=\"_xlnm._FilterDatabase\" localSheetId=\"{i}\" hidden=\"1\">'{s.Name}'!$A$1:${Col(s.Head.Length - 1)}${Math.Max(2, s.Rows.Count + 1)}</definedName>")) +
                    "</definedNames></workbook>");
                Put("xl/_rels/workbook.xml.rels", "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?><Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">" +
                    string.Concat(sheets.Select((s, i) => $"<Relationship Id=\"rId{i + 1}\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet\" Target=\"worksheets/sheet{i + 1}.xml\"/>")) +
                    $"<Relationship Id=\"rId{sheets.Count + 1}\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/styles\" Target=\"styles.xml\"/></Relationships>");
                Put("xl/styles.xml", "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?><styleSheet xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\">" +
                    "<fonts count=\"2\"><font><sz val=\"11\"/><name val=\"Calibri\"/></font><font><b/><sz val=\"11\"/><name val=\"Calibri\"/></font></fonts>" +
                    "<fills count=\"3\"><fill><patternFill patternType=\"none\"/></fill><fill><patternFill patternType=\"gray125\"/></fill><fill><patternFill patternType=\"solid\"><fgColor rgb=\"FFEEF0F3\"/></patternFill></fill></fills>" +
                    "<borders count=\"1\"><border><left/><right/><top/><bottom/><diagonal/></border></borders><cellStyleXfs count=\"1\"><xf numFmtId=\"0\" fontId=\"0\" fillId=\"0\" borderId=\"0\"/></cellStyleXfs>" +
                    "<cellXfs count=\"2\"><xf numFmtId=\"0\" fontId=\"0\" fillId=\"0\" borderId=\"0\" xfId=\"0\"/><xf numFmtId=\"0\" fontId=\"1\" fillId=\"2\" borderId=\"0\" xfId=\"0\" applyFont=\"1\" applyFill=\"1\"/></cellXfs><cellStyles count=\"1\"><cellStyle name=\"Normal\" xfId=\"0\" builtinId=\"0\"/></cellStyles></styleSheet>");
                for (int i = 0; i < sheets.Count; i++) Put($"xl/worksheets/sheet{i + 1}.xml", Sheet(sheets[i].Head, sheets[i].Widths, sheets[i].Rows));
            }
        }

        static string Sheet(string[] head, double[] widths, List<object[]> rows)
        {
            var sb = new StringBuilder();
            sb.Append("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?><worksheet xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\">");
            sb.Append("<sheetViews><sheetView workbookViewId=\"0\"><pane ySplit=\"1\" topLeftCell=\"A2\" activePane=\"bottomLeft\" state=\"frozen\"/></sheetView></sheetViews><cols>");
            for (int c = 0; c < widths.Length; c++) sb.Append($"<col min=\"{c + 1}\" max=\"{c + 1}\" width=\"{widths[c].ToString(CultureInfo.InvariantCulture)}\" customWidth=\"1\"/>");
            sb.Append("</cols><sheetData>");
            void RowXml(int r, object[] cells, bool header)
            {
                sb.Append($"<row r=\"{r}\">");
                for (int c = 0; c < cells.Length; c++)
                {
                    var v = cells[c];
                    if (v == null) continue;
                    string refc = Col(c) + r, style = header ? " s=\"1\"" : "";
                    if (v is long || v is int || v is double)
                        sb.Append($"<c r=\"{refc}\"{style}><v>{Convert.ToDouble(v).ToString(CultureInfo.InvariantCulture)}</v></c>");
                    else
                        sb.Append($"<c r=\"{refc}\" t=\"inlineStr\"{style}><is><t xml:space=\"preserve\">{Esc(v.ToString())}</t></is></c>");
                }
                sb.Append("</row>");
            }
            RowXml(1, head, true);
            for (int i = 0; i < rows.Count; i++) RowXml(i + 2, rows[i], false);
            sb.Append("</sheetData>");
            sb.Append($"<autoFilter ref=\"A1:{Col(head.Length - 1)}{Math.Max(2, rows.Count + 1)}\"/>");
            sb.Append("</worksheet>");
            return sb.ToString();
        }

        static string Esc(string s)
        {
            var sb = new StringBuilder();
            foreach (var ch in s) if (ch == '\t' || ch == '\n' || ch == '\r' || ch >= 0x20) sb.Append(ch);
            return SecurityElement.Escape(sb.ToString());
        }

        static string Col(int i) { var s = ""; i++; while (i > 0) { int m = (i - 1) % 26; s = (char)('A' + m) + s; i = (i - 1) / 26; } return s; }
        internal static object Mm(double[] c, int k) => c == null ? null : (object)Math.Round(c[k] * 304.8);
        static int Order(string s) => s == "failed" ? 0 : s == "geometry" ? 1 : s == "skipped" ? 2 : 3;
        static string Label(string s) => s == "failed" ? "Not rebuilt" : s == "geometry" ? "Kept as shape" : s == "native" ? "Native" : "Skipped";
    }
}
