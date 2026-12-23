using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.Serialization;
using Autodesk.Revit.ApplicationServices;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Events;
using Autodesk.Revit.UI;
using Autodesk.Revit.UI.Events;

namespace RevitBackVer
{
    /// <summary>
    /// Unattended mode, for testing and batch use. When Revit starts and the file
    /// %TEMP%\RevitBackVer\auto_&lt;version&gt;.json exists, the add-in runs the job once, writes
    /// a status file next to it and deletes the job file. Revit stays open (close it afterwards).
    ///
    /// Export job: {"Mode":"export","Input":"C:\\a.rvt","Output":"C:\\a.rbk"}
    /// Import job: {"Mode":"import","Input":"C:\\a.rbk","Output":"C:\\a_2026.rvt","Template":"(optional .rte)","FamilyLibrary":"(optional folder)"}
    /// Downgrade job (same as the ribbon button): {"Mode":"downgrade","Input":"C:\\a.rvt","Target":"2024"}
    /// Verify job, in the newer Revit: {"Mode":"verify","Input":"C:\\a.rvt","Compare":"C:\\a_2024.rvt"}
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
        [DataMember] public string Target;       // downgrade job: Revit version to downgrade to
        [DataMember] public string Compare;      // verify job: the downgraded copy
        [DataMember] public string JobDir;       // status and result files go here instead of the shared folder
        [DataMember] public bool AutoFamilies;   // import job: also search the family folders set up in this Revit
        [DataMember] public bool OpenResult;     // import job: leave the saved model open for the user
    }

    /// <summary>Written once, when a job that has a JobDir ends.</summary>
    [DataContract]
    public class AutoResult
    {
        [DataMember] public string Error;
        [DataMember] public string Output;
        [DataMember] public string Report;
        [DataMember] public int Native;
        [DataMember] public int Geometry;
        [DataMember] public int Skipped;
        [DataMember] public int Failed;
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
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RevitBackVer"),
            Path.Combine(Path.GetTempPath(), "RevitBackVer"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Temp", "RevitBackVer"),
        };
        public static string Dir = Dirs[0];
        public const string StatusName = "auto_status.txt";
        public const string ResultName = "result.json";
        static AutoResult _result;
        static ExternalEvent _open;

        public static void Init(UIControlledApplication app)
        {
            string name = "auto_" + app.ControlledApplication.VersionNumber + ".json";
            string own = Environment.GetEnvironmentVariable(DowngradeRun.JobVariable);
            if (!string.IsNullOrEmpty(own) && File.Exists(own)) { _jobFile = own; Dir = Path.GetDirectoryName(own); }
            else foreach (var d in Dirs)
                if (File.Exists(Path.Combine(d, name))) { Dir = d; _jobFile = Path.Combine(d, name); break; }
            if (_jobFile == null) return;
            try { using (var s = File.OpenRead(_jobFile)) _job = Json.Read<AutoJob>(s); }
            catch (Exception ex) { Status("ERROR reading job: " + ex.Message); return; }
            File.Delete(_jobFile);
            if (!string.IsNullOrEmpty(_job.JobDir)) Dir = _job.JobDir;
            _uic = app;
            app.DialogBoxShowing += OnDialog;
            app.ControlledApplication.FailuresProcessing += OnFailures;
            app.ControlledApplication.ApplicationInitialized += OnInitialized;
            Status("job found: " + _jobFile);
        }

        static void Status(string text)
        {
            Directory.CreateDirectory(Dir);
            File.AppendAllText(Path.Combine(Dir, StatusName), DateTime.Now.ToString("s") + " " + text + Environment.NewLine);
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
                else if (_job.Mode == "downgrade") RunDowngrade(app);
                else if (_job.Mode == "verify") RunVerify(app);
                else RunImport(app);
                Status("DONE " + _job.Output);
            }
            catch (Exception ex)
            {
                Status("ERROR " + ex);
                _result = new AutoResult { Error = ex.Message };
            }
            finally
            {
                _uic.DialogBoxShowing -= OnDialog;
                app.FailuresProcessing -= OnFailures;
            }
            Finish();
        }

        static void Finish()
        {
            if (string.IsNullOrEmpty(_job.JobDir) || _result == null) return;
            // Written under another name first, so that the waiting Revit never reads half a file.
            string file = Path.Combine(Dir, ResultName);
            Json.WriteFile(file + ".tmp", _result);
            File.Move(file + ".tmp", file);
            if (_result.Error != null) return;
            try { File.Delete(_job.Input); } catch { } // the package of a one-click run is temporary; kept on failure
            if (!_job.OpenResult) return;
            // A document cannot be activated inside this event, only from an external event.
            try { _open = ExternalEvent.Create(new OpenResultHandler(_result.Output)); _open.Raise(); }
            catch (Exception ex) { Status("could not open the result: " + ex.Message); }
        }

        class OpenResultHandler : IExternalEventHandler
        {
            readonly string _path;
            public OpenResultHandler(string path) { _path = path; }
            public string GetName() => "BackVer: open result";
            public void Execute(UIApplication app)
            {
                try { app.OpenAndActivateDocument(_path); Status("opened " + _path); }
                catch (Exception ex) { Status("could not open the result: " + ex.Message); }
            }
        }

        static void RunDowngrade(Application app)
        {
            var doc = Open(app);
            try
            {
                var run = DowngradeRun.Create(doc, _job.Target);
                _job.Output = run.Output;
                run.Start(doc, _job.Images ?? 300, Status);
                Status("job folder: " + run.JobDir);
            }
            finally { doc.Close(false); }
        }

        static void RunVerify(Application app)
        {
            var doc = Open(app);
            try
            {
                var (r, path) = Verifier.Run(doc, _job.Compare, _job.Output, _job.Images ?? 200, Status);
                _job.Output = path;
                Status($"verified checked={r.Checked} same={r.Same} missing={r.Missing} shapes={r.Shapes} geometry={r.Geometry} data={r.Data} values={r.ValuesChanged}/{r.ValuesCompared}");
            }
            finally { doc.Close(false); }
        }

        static Document Open(Application app)
        {
            var mp = ModelPathUtils.ConvertUserVisiblePathToModelPath(_job.Input);
            var opt = new OpenOptions();
            if (BasicFileInfo.Extract(_job.Input).IsWorkshared) opt.DetachFromCentralOption = DetachFromCentralOption.DetachAndPreserveWorksets;
            return app.OpenDocumentFile(mp, opt);
        }

        /// <summary>The folder given in the job, then the library folders set in this Revit's options, then Autodesk's default one.</summary>
        static string[] FamilyFolders(Application app)
        {
            var list = new List<string> { _job.FamilyLibrary };
            if (_job.AutoFamilies)
            {
                try { list.AddRange(app.GetLibraryPaths().Values); } catch (Exception ex) { Status("library paths: " + ex.Message); }
                list.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Autodesk", "RVT " + app.VersionNumber, "Libraries"));
            }
            return list.Where(d => !string.IsNullOrEmpty(d) && Directory.Exists(d)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        }

        static void RunExport(Application app)
        {
            var doc = Open(app);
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
                imp = new Importer(doc, zip, FamilyFolders(app)) { Progress = s => Status("STEP Rebuilding: " + s) };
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
            _result = new AutoResult { Output = _job.Output, Report = reportPath, Native = r.Native, Geometry = r.Geometry, Skipped = r.Skipped, Failed = r.Failed };
        }
    }
}
