using System;
using System.IO;
using System.IO.Compression;
using System.Runtime.Serialization;
using Autodesk.Revit.ApplicationServices;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Events;
using Autodesk.Revit.UI;
using Autodesk.Revit.UI.Events;

namespace RevitBackSave
{
    /// <summary>
    /// Unattended mode, for testing and batch use. When Revit starts and the file
    /// %TEMP%\RevitBackSave\auto_&lt;version&gt;.json exists, the add-in runs the job once, writes
    /// a status file next to it and deletes the job file. Revit stays open (close it afterwards).
    ///
    /// Export job: {"Mode":"export","Input":"C:\\a.rvt","Output":"C:\\a.rbk"}
    /// Import job: {"Mode":"import","Input":"C:\\a.rbk","Output":"C:\\a_2026.rvt","Template":"(optional .rte)","FamilyLibrary":"(optional folder)"}
    /// </summary>
    [DataContract]
    public class AutoJob
    {
        [DataMember] public string Mode;
        [DataMember] public string Input;
        [DataMember] public string Output;
        [DataMember] public string Template;
        [DataMember] public string FamilyLibrary;
        [DataMember] public int? Images;   // max pictures, default 300, 0 = none
    }

    public static class Auto
    {
        static string _jobFile;
        static AutoJob _job;
        static UIControlledApplication _uic;

        // Job folders, checked in order. LocalApplicationData does not depend on the TEMP variable,
        // which can differ when Revit is started from another program.
        static readonly string[] Dirs =
        {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RevitBackSave"),
            Path.Combine(Path.GetTempPath(), "RevitBackSave"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Temp", "RevitBackSave"),
        };
        public static string Dir = Dirs[0];

        public static void Init(UIControlledApplication app)
        {
            string name = "auto_" + app.ControlledApplication.VersionNumber + ".json";
            foreach (var d in Dirs)
                if (File.Exists(Path.Combine(d, name))) { Dir = d; _jobFile = Path.Combine(d, name); break; }
            if (_jobFile == null) return;
            try { using (var s = File.OpenRead(_jobFile)) _job = Json.Read<AutoJob>(s); }
            catch (Exception ex) { Status("ERROR reading job: " + ex.Message); return; }
            File.Delete(_jobFile);
            _uic = app;
            app.DialogBoxShowing += OnDialog;
            app.ControlledApplication.FailuresProcessing += OnFailures;
            app.ControlledApplication.ApplicationInitialized += OnInitialized;
            Status("job found: " + _jobFile);
        }

        static void Status(string text)
        {
            Directory.CreateDirectory(Dir);
            File.AppendAllText(Path.Combine(Dir, "auto_status.txt"), DateTime.Now.ToString("s") + " " + text + Environment.NewLine);
        }

        static void OnDialog(object sender, DialogBoxShowingEventArgs e)
        {
            // Dismiss any modal dialog so the unattended run never blocks.
            try { Status("dialog dismissed: " + e.DialogId); e.OverrideResult(1); } catch { }
        }

        static void OnFailures(object sender, FailuresProcessingEventArgs e)
        {
            var fa = e.GetFailuresAccessor();
            foreach (var f in fa.GetFailureMessages())
                if (f.GetSeverity() == FailureSeverity.Warning) fa.DeleteWarning(f);
        }

        static void OnInitialized(object sender, ApplicationInitializedEventArgs e)
        {
            _uic.ControlledApplication.ApplicationInitialized -= OnInitialized;
            var app = (Application)sender;
            try
            {
                Status("START " + _job.Mode + " in Revit " + app.VersionNumber + ": " + _job.Input);
                if (_job.Mode == "export") RunExport(app);
                else RunImport(app);
                Status("DONE " + _job.Output);
            }
            catch (Exception ex) { Status("ERROR " + ex); }
            finally
            {
                _uic.DialogBoxShowing -= OnDialog;
                app.FailuresProcessing -= OnFailures;
            }
        }

        static void RunExport(Application app)
        {
            var mp = ModelPathUtils.ConvertUserVisiblePathToModelPath(_job.Input);
            var opt = new OpenOptions();
            if (BasicFileInfo.Extract(_job.Input).IsWorkshared) opt.DetachFromCentralOption = DetachFromCentralOption.DetachAndPreserveWorksets;
            var doc = app.OpenDocumentFile(mp, opt);
            try
            {
                var ex = new Exporter(doc) { MaxImages = _job.Images ?? 300, Log = Status };
                ex.Run(_job.Output, app.VersionNumber);
                var m = ex.Model;
                Status($"exported levels={m.Levels.Count} grids={m.Grids.Count} walls={m.Walls.Count} slabs={m.Slabs.Count} instances={m.Instances.Count} rooms={m.Rooms.Count} others={m.Others.Count} views={m.Views.Count} sheets={m.Sheets.Count} schedules={m.Schedules.Count}");
            }
            finally { doc.Close(false); }
        }

        static void RunImport(Application app)
        {
            string template = string.IsNullOrEmpty(_job.Template) ? app.DefaultProjectTemplate : _job.Template;
            var doc = string.IsNullOrEmpty(template) || !File.Exists(template)
                ? app.NewProjectDocument(UnitSystem.Metric)
                : app.NewProjectDocument(template);
            Importer imp;
            string reportPath;
            using (var zip = ZipFile.OpenRead(_job.Input))
            {
                imp = new Importer(doc, zip, _job.FamilyLibrary);
                imp.Run();
                reportPath = ReportFiles.Save(_job.Output, imp.Report, zip);
            }
            var r = imp.Report;
            Status("report: " + reportPath + " (lost items: " + r.Lost.Count + ")");
            Status($"imported native={r.Native} geometry={r.Geometry} skipped={r.Skipped} failed={r.Failed} paramsSet={r.ParamsSet} paramsFailed={r.ParamsFailed}");
            foreach (var l in r.Log) Status("  log: " + l);
            if (File.Exists(_job.Output)) File.Delete(_job.Output);
            doc.SaveAs(_job.Output, new SaveAsOptions { OverwriteExistingFile = true });
            doc.Close(false);
        }
    }
}
