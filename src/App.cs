using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Windows.Forms;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using TaskDialog = Autodesk.Revit.UI.TaskDialog;
using TaskDialogResult = Autodesk.Revit.UI.TaskDialogResult;

namespace RevitBackVer
{
    public class App : IExternalApplication
    {
        public Result OnStartup(UIControlledApplication app)
        {
            const string tab = "BackVer";
            try { app.CreateRibbonTab(tab); } catch { }
            var panel = app.CreateRibbonPanel(tab, "Downgrade");
            string dll = Assembly.GetExecutingAssembly().Location;
            var b1 = new PushButtonData("BsExport", "1. Export\n(newer Revit)", dll, typeof(ExportCommand).FullName)
            { ToolTip = "Run in the NEWER Revit: export the open model to a .rbk package." };
            var b2 = new PushButtonData("BsImport", "2. Rebuild\n(older Revit)", dll, typeof(ImportCommand).FullName)
            { ToolTip = "Run in the OLDER Revit, in a new project made from your template: rebuild the model from a .rbk package." };
            b1.LargeImage = Icon("export32.png"); b1.Image = Icon("export16.png");
            b2.LargeImage = Icon("import32.png"); b2.Image = Icon("import16.png");
            AddDowngradeButton(panel, dll, app.ControlledApplication.VersionNumber);
            var manual = (PulldownButton)panel.AddItem(new PulldownButtonData("BsManual", "Manual\nsteps")
            { ToolTip = "Export and rebuild by hand, for example when the two Revit versions are on different computers.", LargeImage = b1.LargeImage, Image = b1.Image });
            manual.AddPushButton(b1);
            manual.AddPushButton(b2);
            panel.AddItem(new PushButtonData("BsVerify", "Verify\na copy", dll, typeof(VerifyCommand).FullName)
            {
                ToolTip = "Compare the open original with a downgraded copy made by BackVer or any other tool. " +
                          "Lists what is missing, became a shape or changed, in a PDF with pictures and an Excel file. Nothing is uploaded and no file is changed.",
                LargeImage = Icon("export32.png"), Image = Icon("export16.png"),
            });
            Auto.Init(app);
            return Result.Succeeded;
        }

        /// <summary>One button per ribbon: a plain button when there is one older Revit, a list when there are more.</summary>
        static void AddDowngradeButton(RibbonPanel panel, string dll, string version)
        {
            var targets = DowngradeRun.Targets(version);
            if (targets.Count == 0) return;
            const string tip = "Rebuild the open model in an older Revit. BackVer exports it, starts the older Revit, " +
                               "finds the families, then saves the .rvt and the report next to the original. The original is not changed.";
            PushButtonData Item(string v, string text) =>
                new PushButtonData("BsDowngrade" + v, text, dll, "RevitBackVer.DowngradeTo" + v)
                { ToolTip = tip, LargeImage = Icon("import32.png"), Image = Icon("import16.png") };
            if (targets.Count == 1) { panel.AddItem(Item(targets[0], "Downgrade\nto " + targets[0])); return; }
            var list = (PulldownButton)panel.AddItem(new PulldownButtonData("BsDowngrade", "Downgrade\nto...")
            { ToolTip = tip, LargeImage = Icon("import32.png"), Image = Icon("import16.png") });
            foreach (var v in targets) list.AddPushButton(Item(v, "Revit " + v));
        }

        public Result OnShutdown(UIControlledApplication app) => Result.Succeeded;

        static System.Windows.Media.ImageSource Icon(string name)
        {
            try
            {
                var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("RevitBackVer.Resources." + name);
                if (s == null) return null;
                var img = new System.Windows.Media.Imaging.BitmapImage();
                img.BeginInit();
                img.StreamSource = s;
                img.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
                img.EndInit();
                img.Freeze();
                return img;
            }
            catch { return null; }
        }
    }

    [Transaction(TransactionMode.Manual)]
    public class ExportCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData data, ref string message, ElementSet elements)
        {
            var doc = data.Application.ActiveUIDocument?.Document;
            if (doc == null || doc.IsFamilyDocument)
            {
                TaskDialog.Show("BackVer", "Open a project (.rvt) first.");
                return Result.Cancelled;
            }
            string name = string.IsNullOrEmpty(doc.PathName) ? doc.Title : Path.GetFileNameWithoutExtension(doc.PathName);
            using (var dlg = new SaveFileDialog { Filter = "BackVer package (*.rbk)|*.rbk", FileName = name + "_R" + doc.Application.VersionNumber + ".rbk" })
            {
                if (dlg.ShowDialog() != DialogResult.OK) return Result.Cancelled;
                try
                {
                    var ex = new Exporter(doc);
                    var td0 = new TaskDialog("BackVer")
                    {
                        MainInstruction = "Take pictures for the report?",
                        MainContent = "BackVer takes a picture of each element that may not come back as a native element, and of each 2D item " +
                                      "(up to 300 pictures, about 10 minutes at most). The original model is not changed.",
                        CommonButtons = TaskDialogCommonButtons.Yes | TaskDialogCommonButtons.No,
                    };
                    if (td0.Show() != TaskDialogResult.Yes) ex.MaxImages = 0;
                    ex.Run(dlg.FileName, doc.Application.VersionNumber);
                    var m = ex.Model;
                    TaskDialog.Show("BackVer", $"Exported: {dlg.FileName}\n\n" +
                        $"Levels: {m.Levels.Count}, Grids: {m.Grids.Count}, Walls: {m.Walls.Count}, Floors/Ceilings: {m.Slabs.Count}\n" +
                        $"Family instances: {m.Instances.Count}, Rooms: {m.Rooms.Count}, Other elements: {m.Others.Count}, 2D items: {m.Annotations.Count}\n" +
                        $"View: {m.Views.Count}, Sheet: {m.Sheets.Count}, Schedule: {m.Schedules.Count}\n\n" +
                        "Next: open the older Revit, create a new project from your template, then click '2. Rebuild'.");
                    return Result.Succeeded;
                }
                catch (Exception e)
                {
                    message = e.Message;
                    TaskDialog.Show("BackVer", "Export failed: " + e);
                    return Result.Failed;
                }
            }
        }
    }

    [Transaction(TransactionMode.Manual)]
    public class ImportCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData data, ref string message, ElementSet elements)
        {
            var doc = data.Application.ActiveUIDocument?.Document;
            if (doc == null || doc.IsFamilyDocument)
            {
                TaskDialog.Show("BackVer", "Create a new project (File > New > Project) from your template, then run this again.");
                return Result.Cancelled;
            }
            string pkg;
            using (var dlg = new OpenFileDialog { Filter = "BackVer package (*.rbk)|*.rbk" })
            {
                if (dlg.ShowDialog() != DialogResult.OK) return Result.Cancelled;
                pkg = dlg.FileName;
            }
            string lib = null;
            var ask = new TaskDialog("BackVer")
            {
                MainInstruction = "Family library for this Revit version",
                MainContent = "If you have a folder of .rfa files for this Revit version (same family names as the original model), " +
                              "BackVer loads them so doors, windows, furniture... come back as real families. " +
                              "Families it cannot find are kept as shapes (DirectShape) with all their parameters.",
                CommonButtons = TaskDialogCommonButtons.Yes | TaskDialogCommonButtons.No,
                FooterText = "Yes = choose a folder, No = skip",
            };
            if (ask.Show() == TaskDialogResult.Yes)
            {
                using (var fd = new FolderBrowserDialog { Description = "Choose the family library folder (.rfa)" })
                    if (fd.ShowDialog() == DialogResult.OK) lib = fd.SelectedPath;
            }

            try
            {
                Importer imp;
                string reportPath;
                using (var zip = ZipFile.OpenRead(pkg))
                {
                    imp = new Importer(doc, zip, lib);
                    imp.Run();
                    reportPath = ReportFiles.Save(pkg, imp.Report, zip);
                }
                var r = imp.Report;
                var td = new TaskDialog("BackVer")
                {
                    MainInstruction = "Rebuild finished",
                    MainContent =
                        $"Rebuilt as native elements: {r.Native}\n" +
                        $"Kept as shapes (DirectShape): {r.Geometry}\n" +
                        $"Skipped (created by a parent family or kept through other elements): {r.Skipped}\n" +
                        $"Not rebuilt: {r.Failed}\n" +
                        $"Parameter values written: {r.ParamsSet} (failed: {r.ParamsFailed})\n\n" +
                        $"Report: {reportPath}\nThe PDF shows a picture, location and type for every item that was not kept natively.\n\n" +
                        $"Use Save As to save the .rvt in Revit {doc.Application.VersionNumber}.",
                };
                td.Show();
                return Result.Succeeded;
            }
            catch (Exception e)
            {
                message = e.Message;
                TaskDialog.Show("BackVer", "Rebuild failed: " + e);
                return Result.Failed;
            }
        }
    }
}
