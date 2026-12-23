using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Autodesk.Revit.UI.Events;
using TaskDialog = Autodesk.Revit.UI.TaskDialog;

namespace RevitBackVer
{
    /// <summary>Writes the result of a verification as PDF, Excel and JSON next to the downgraded copy.</summary>
    public static class VerifyFiles
    {
        static readonly (int, int, int) Red = (185, 28, 28), Orange = (180, 83, 9), Blue = (55, 48, 163), Green = (22, 163, 74);

        public static string Save(string basePath, VerifyReport r, Dictionary<string, byte[]> images)
        {
            string stem = Path.Combine(Path.GetDirectoryName(basePath), Path.GetFileNameWithoutExtension(basePath) + "_verify");
            string xlsx = stem + ".xlsx", pdf = stem + ".pdf";
            try { WriteXlsx(xlsx, r); }
            catch (Exception ex) { r.Log.Add("Excel report failed: " + ex.Message); xlsx = null; }
            try { WritePdf(pdf, r, images, xlsx == null ? null : Path.GetFileName(xlsx)); }
            catch (Exception ex) { r.Log.Add("PDF report failed: " + ex.Message); pdf = null; }
            Json.WriteFile(stem + ".json", r);
            return pdf ?? stem + ".json";
        }

        static string Label(string s) => s == "missing" ? "Missing" : s == "shape" ? "Now a shape" : s == "geometry" ? "Changed" : "Data changed";
        static int Order(string s) => s == "missing" ? 0 : s == "geometry" ? 1 : s == "shape" ? 2 : 3;

        static void WritePdf(string path, VerifyReport r, Dictionary<string, byte[]> images, string xlsxName)
        {
            var pdf = new PdfDoc();
            var doc = new ReportPdf.Painter(pdf, "BackVer – Verification  ·  " + r.OriginalFile + "  ·  " + r.CopyFile);
            byte[] Png(string key) => key != null && images.TryGetValue(key, out var b) ? b : null;

            doc.Title("Downgrade verification", $"Original: {r.OriginalFile} (opened in Revit {r.OriginalVersion})   ·   Downgraded copy: {r.CopyFile} (Revit {r.CopyVersion})   ·   {r.VerifiedAt}");
            doc.Stats(new[]
            {
                ("Identical", r.Same, Green),
                ("Missing", r.Missing, Red),
                ("Geometry or type changed", r.Geometry, Red),
                ("Now a shape", r.Shapes, Orange),
                ("Only data changed", r.Data, Blue),
            });
            doc.Line($"{r.Checked} model elements, views and 2D items checked, {Share(r.Same, r.Checked)} identical.");
            doc.Line($"{r.ValuesCompared} parameter values compared, {r.ValuesChanged} different.");
            if (r.NewIds > 0) doc.Line($"{r.NewIds} elements were found again under a new ID, matched by type and place. Links or tools that rely on the old IDs will not find them.");
            if (r.InternalData.Count > 0) doc.Line($"{r.InternalData.Sum(c => c.Count)} internal data records (settings, assets, sketches) are missing or were recreated. See section C.");
            if (xlsxName != null) doc.Line("Full list with every element ID and value: " + xlsxName);
            foreach (var l in r.Log) doc.Line("Note: " + l);

            if (r.Items.Count > 0)
            {
                doc.Heading("By category");
                doc.Table(new[] { "Category", "Missing", "Changed", "Now a shape", "Data only" }, new double[] { 540, 140, 140, 140, 140 },
                    r.Items.GroupBy(i => i.Category).OrderByDescending(g => g.Count(i => i.Status != "data")).ThenByDescending(g => g.Count())
                        .Select(g => new[] { g.Key }.Concat(new[] { "missing", "geometry", "shape", "data" }.Select(s => g.Count(i => i.Status == s)).Select(n => n == 0 ? "" : n.ToString())).ToArray()));
            }

            if (r.LevelImages.Count > 0)
            {
                doc.Section("Overview by level", "Red: missing. Orange: changed or now a shape. Everything else is grey.");
                foreach (var l in r.LevelImages)
                    doc.Figure(ReportPdf.Image(Png(l.Image), false), $"{l.Level}  ·  plan \"{l.View}\"  ·  {l.Red} missing, {l.Orange} changed");
            }

            Cards("A. Missing or changed", "One card per family type. The picture is taken in the original and shows the items in red. Every ID is in the Excel file.",
                r.Items.Where(i => i.Status == "missing" || i.Status == "geometry"));
            Cards("B. Now a plain shape", "These look the same but can no longer be edited as a family or system element.", r.Items.Where(i => i.Status == "shape"));

            void Cards(string title, string note, IEnumerable<VerifyItem> source)
            {
                var groups = source.GroupBy(i => (i.Status, i.Category, Type: ReportPdf.Join(i.Family, i.Type)))
                    .OrderBy(g => Order(g.Key.Status)).ThenByDescending(g => g.Count()).ToList();
                if (groups.Count == 0) return;
                doc.Section($"{title} ({groups.Sum(g => g.Count())} items in {groups.Count} groups)", note);
                foreach (var g in groups)
                    doc.Card(Label(g.Key.Status), g.Key.Status == "shape" ? Orange : Red, ReportPdf.Image(Png(g.Select(i => i.Image).FirstOrDefault(x => x != null)), true), new[]
                    {
                        ("Category", g.Key.Category),
                        ("Family / Type", g.Key.Type.Length > 0 ? g.Key.Type : ReportPdf.Distinct(g.Select(i => i.Name))),
                        ("Count", g.Count().ToString()),
                        ("What changed", ReportPdf.Distinct(g.Select(i => i.Note))),
                        ("Levels", ReportPdf.Distinct(g.Select(i => i.Level))),
                        ("Views", ReportPdf.Distinct(g.Select(i => i.View))),
                        ("IDs", ReportPdf.IdList(g.Select(i => i.Id))),
                    });
            }

            if (r.Values.Count + r.InternalData.Count + r.Extra.Count > 0)
                doc.Section("C. Data", "Parameter values that differ, and items without a place in the model.");
            if (r.Values.Count > 0)
                doc.Table(new[] { "Parameter", "Category", "Count", "Example: original", "Example: copy" }, new double[] { 260, 230, 70, 270, 270 },
                    r.Values.GroupBy(v => (v.Parameter, v.Category)).OrderByDescending(g => g.Count()).Take(60)
                        .Select(g => new[] { g.Key.Parameter, g.Key.Category, g.Count().ToString(), g.First().Original, g.First().Copy }));
            if (r.InternalData.Count + r.Extra.Count > 0)
                doc.Table(new[] { "Category", "Count", "Result" }, new double[] { 500, 100, 500 },
                    r.InternalData.OrderByDescending(c => c.Count).Concat(r.Extra).Select(c => new[] { c.Category, c.Count.ToString(), c.Reason }));
            pdf.Save(path);
        }

        /// <summary>Never rounds up to 100 % while something differs.</summary>
        static string Share(int part, int all) =>
            all == 0 ? "0 %" : part == all ? "100 %" : (Math.Floor(1000.0 * part / all) / 10).ToString("0.0") + " %";

        static void WriteXlsx(string path, VerifyReport r)
        {
            ReportXlsx.WriteBook(path, new List<(string, string[], double[], List<object[]>)>
            {
                ("Differences", new[] { "Result", "Category", "Family", "Type", "Name", "Original ID", "ID in copy", "Level", "View", "X (mm)", "Y (mm)", "Z (mm)", "What changed" },
                    new double[] { 16, 22, 28, 28, 28, 11, 11, 14, 22, 10, 10, 10, 60 },
                    r.Items.OrderBy(i => Order(i.Status)).ThenBy(i => i.Category).ThenBy(i => i.Type).Select(i => new object[]
                        { Label(i.Status), i.Category, i.Family, i.Type, i.Name, i.Id, i.NewId >= 0 ? (object)i.NewId : null, i.Level, i.View,
                          ReportXlsx.Mm(i.Center, 0), ReportXlsx.Mm(i.Center, 1), ReportXlsx.Mm(i.Center, 2), i.Note }).ToList()),
                ("Values", new[] { "Original ID", "Category", "Name", "Parameter", "Original", "Copy", "Internal data" }, new double[] { 11, 24, 30, 30, 40, 40, 14 },
                    r.Values.Select(v => new object[] { v.Id, v.Category, v.Name, v.Parameter, v.Original, v.Copy, v.Internal ? "yes" : null }).ToList()),
                ("Other", new[] { "Category", "Count", "Result" }, new double[] { 40, 10, 40 },
                    r.InternalData.Concat(r.Extra).Select(c => new object[] { c.Category, c.Count, c.Reason }).ToList()),
            });
        }
    }

    [Transaction(TransactionMode.Manual)]
    public class VerifyCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData data, ref string message, ElementSet elements)
        {
            var app = data.Application;
            var doc = app.ActiveUIDocument?.Document;
            if (doc == null || doc.IsFamilyDocument)
            {
                TaskDialog.Show("BackVer", "Open the original project (.rvt) first, then run Verify.");
                return Result.Cancelled;
            }
            string copy;
            using (var dlg = new OpenFileDialog { Title = "Choose the downgraded copy", Filter = "Revit project (*.rvt)|*.rvt" })
            {
                if (dlg.ShowDialog() != DialogResult.OK) return Result.Cancelled;
                copy = dlg.FileName;
            }
            // Missing links and similar messages of the copy must not stop the run.
            EventHandler<DialogBoxShowingEventArgs> quiet = (s, e) => { try { e.OverrideResult(1); } catch { } };
            app.DialogBoxShowing += quiet;
            VerifyReport r; string path;
            try
            {
                Cursor.Current = Cursors.WaitCursor;
                (r, path) = Verifier.Run(doc, copy);
            }
            catch (Exception e)
            {
                app.DialogBoxShowing -= quiet;
                message = e.Message;
                TaskDialog.Show("BackVer", "Verify could not finish: " + e.Message);
                return Result.Failed;
            }
            finally { app.DialogBoxShowing -= quiet; Cursor.Current = Cursors.Default; }

            var td = new TaskDialog("BackVer")
            {
                MainInstruction = r.Same == r.Checked && r.ValuesChanged == 0 ? "No differences found" : "Differences found",
                MainContent = $"Checked: {r.Checked}\nIdentical: {r.Same}\nMissing: {r.Missing}\nGeometry or type changed: {r.Geometry}\nNow a shape: {r.Shapes}\n" +
                              $"Only data changed: {r.Data}\nParameter values different: {r.ValuesChanged} of {r.ValuesCompared}\n\nReport: {path}",
                CommonButtons = TaskDialogCommonButtons.Close,
            };
            td.AddCommandLink(TaskDialogCommandLinkId.CommandLink1, "Open the report");
            if (td.Show() == TaskDialogResult.CommandLink1)
                try { Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }); } catch { }
            return Result.Succeeded;
        }
    }
}
