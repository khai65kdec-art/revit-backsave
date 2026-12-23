using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Windows.Forms;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using TaskDialog = Autodesk.Revit.UI.TaskDialog;

namespace RevitBackVer
{
    /// <summary>
    /// One-click downgrade. Runs in the NEWER Revit: exports the open model, starts the older Revit
    /// with a rebuild job, and follows that job until the .rvt and the report are saved.
    /// </summary>
    public class DowngradeRun
    {
        /// <summary>Tells the Revit started by this class where its job is. Only that process sees it,
        /// so a Revit that the user opens by hand never picks the job up.</summary>
        public const string JobVariable = "REVITBACKVER_JOB";
        const int OldestVersion = 2022;
        static readonly Version MinTargetAddin = new Version(1, 1);

        public readonly string Target;
        public readonly string JobDir;
        public readonly string Output;
        public Process Revit;

        DowngradeRun(string target, string output)
        {
            Target = target;
            Output = output;
            JobDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RevitBackVer", "jobs",
                DateTime.Now.ToString("yyyyMMdd_HHmmss") + "_" + Guid.NewGuid().ToString("N").Substring(0, 6));
        }

        // ------------------------------------------------------------ which versions

        public static string RevitExe(string version)
        {
            var roots = new List<string>();
            try { roots.Add(Path.GetDirectoryName(Path.GetDirectoryName(Process.GetCurrentProcess().MainModule.FileName))); } catch { }
            roots.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Autodesk"));
            return roots.Where(r => r != null).Select(r => Path.Combine(r, "Revit " + version, "Revit.exe")).FirstOrDefault(File.Exists);
        }

        /// <summary>Installed Revit versions older than this one, newest first.</summary>
        public static List<string> Targets(string current)
        {
            var list = new List<string>();
            if (!int.TryParse(current, out int cur)) return list;
            for (int v = cur - 1; v >= OldestVersion; v--)
                if (RevitExe(v.ToString()) != null) list.Add(v.ToString());
            return list;
        }

        static bool AddinReady(string version)
        {
            foreach (var root in new[] { Environment.SpecialFolder.ApplicationData, Environment.SpecialFolder.CommonApplicationData })
            {
                string dll = Path.Combine(Environment.GetFolderPath(root), "Autodesk", "Revit", "Addins", version, "RevitBackVer", "RevitBackVer.dll");
                if (File.Exists(dll) && Version.TryParse(FileVersionInfo.GetVersionInfo(dll).FileVersion, out var v)) return v >= MinTargetAddin;
            }
            return false;
        }

        // ------------------------------------------------------------ run

        /// <summary>Checks everything that can be checked before the slow part. Throws with a message for the user.</summary>
        public static DowngradeRun Create(Document doc, string target)
        {
            if (RevitExe(target) == null) throw new InvalidOperationException("Revit " + target + " is not installed on this computer.");
            if (!AddinReady(target))
                throw new InvalidOperationException("BackVer in Revit " + target + " is missing or too old. Close Revit and run Install.cmd again: it updates every Revit version at once.");
            return new DowngradeRun(target, OutputPath(doc, target));
        }

        /// <summary>Next to the model, or Documents\BackVer for unsaved, cloud and read-only locations. Never an existing file.</summary>
        static string OutputPath(Document doc, string target)
        {
            string dir = null, name = doc.Title;
            try
            {
                if (!string.IsNullOrEmpty(doc.PathName) && !doc.IsModelInCloud && File.Exists(doc.PathName))
                {
                    dir = Path.GetDirectoryName(doc.PathName);
                    name = Path.GetFileNameWithoutExtension(doc.PathName);
                }
            }
            catch { }
            if (dir == null || !CanWrite(dir))
            {
                dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "BackVer");
                Directory.CreateDirectory(dir);
            }
            foreach (var c in Path.GetInvalidFileNameChars()) name = name.Replace(c, '_');
            string stem = Path.Combine(dir, name + "_R" + target), path = stem;
            for (int i = 2; File.Exists(path + ".rvt") || File.Exists(path + "_report.pdf") || File.Exists(path + "_report.xlsx") || File.Exists(path + "_report.json"); i++)
                path = stem + "_" + i;
            return path + ".rvt";
        }

        static bool CanWrite(string dir)
        {
            try
            {
                using (File.Create(Path.Combine(dir, ".backver_" + Guid.NewGuid().ToString("N")), 1, FileOptions.DeleteOnClose)) return true;
            }
            catch { return false; }
        }

        /// <summary>Exports the open model and starts the older Revit. Returns as soon as that Revit is started.</summary>
        public void Start(Document doc, int maxImages, Action<string> log)
        {
            Directory.CreateDirectory(JobDir);
            string rbk = Path.Combine(JobDir, "model.rbk"), job = Path.Combine(JobDir, "job.json");
            log("Reading the model...");
            // One click means nobody chose to wait for pictures, so they get less time than in the manual export.
            var ex = new Exporter(doc) { MaxImages = maxImages, ImageBudget = TimeSpan.FromMinutes(3), Log = log };
            ex.Run(rbk, doc.Application.VersionNumber);

            Json.WriteFile(job, new AutoJob { Mode = "import", Input = rbk, Output = Output, JobDir = JobDir, AutoFamilies = true, OpenResult = true });
            log("Starting Revit " + Target + "...");
            var psi = new ProcessStartInfo(RevitExe(Target)) { UseShellExecute = false };
            psi.EnvironmentVariables[JobVariable] = job;
            Revit = Process.Start(psi);
        }

        // ------------------------------------------------------------ follow

        public string LastStatus()
        {
            try
            {
                using (var fs = new FileStream(Path.Combine(JobDir, Auto.StatusName), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (var r = new StreamReader(fs, Encoding.UTF8))
                {
                    string last = null, line;
                    while ((line = r.ReadLine()) != null)
                    {
                        int i = line.IndexOf("STEP ", StringComparison.Ordinal);
                        if (i >= 0) last = line.Substring(i + 5);
                        else if (last == null) last = "Revit " + Target + " is starting...";
                    }
                    return last;
                }
            }
            catch (IOException) { return null; }
        }

        /// <summary>Null while the job is still running.</summary>
        public AutoResult Result()
        {
            string f = Path.Combine(JobDir, Auto.ResultName);
            if (File.Exists(f))
                using (var s = File.OpenRead(f)) return Json.Read<AutoResult>(s);
            if (Revit != null && Revit.HasExited)
                return new AutoResult { Error = "Revit " + Target + " was closed before the model was rebuilt." };
            return null;
        }
    }

    /// <summary>Small modeless window that shows progress and then the result. Revit stays usable.</summary>
    public class DowngradeWindow : System.Windows.Forms.Form
    {
        readonly DowngradeRun _run;
        readonly Label _title = new Label { AutoSize = false, Dock = DockStyle.Top, Height = 34, Font = new Font("Segoe UI", 12f, FontStyle.Bold) };
        readonly Label _text = new Label { AutoSize = false, Dock = DockStyle.Fill, Font = new Font("Segoe UI", 9.5f) };
        readonly ProgressBar _bar = new ProgressBar { Dock = DockStyle.Bottom, Height = 8, Style = ProgressBarStyle.Marquee };
        readonly FlowLayoutPanel _buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 40, FlowDirection = FlowDirection.RightToLeft, Visible = false };
        readonly Timer _timer = new Timer { Interval = 1000 };
        readonly Stopwatch _clock = new Stopwatch();

        public DowngradeWindow(DowngradeRun run)
        {
            _run = run;
            Text = "BackVer";
            ClientSize = new Size(500, 215);
            Padding = new Padding(16, 12, 16, 12);
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.CenterScreen;
            _title.Text = "Downgrading to Revit " + run.Target;
            Controls.Add(_text);
            Controls.Add(_title);
            Controls.Add(_bar);
            Controls.Add(_buttons);
            _timer.Tick += (s, e) => Poll();
        }

        /// <summary>Used while the export blocks Revit's UI thread, so the window repaints itself.</summary>
        public void Say(string text) { _text.Text = text; Refresh(); }

        public void Follow() { _clock.Start(); _timer.Start(); Poll(); }

        void Poll()
        {
            AutoResult r;
            try { r = _run.Result(); }
            catch (Exception) { return; } // result file is still being written: try again on the next tick
            if (r != null) { Finish(r); return; }

            string status = _run.LastStatus();
            if (status != null) _text.Text = status + "\n\nYou can keep working here. / Bạn cứ làm việc tiếp ở đây.";
            else
            {
                _text.Text = "Starting Revit " + _run.Target + "..." + (_clock.Elapsed.TotalSeconds < 30 ? "" :
                    "\n\nIf Revit " + _run.Target + " asks about the BackVer add-in, click \"Always Load\". It asks only once." +
                    "\nNếu Revit " + _run.Target + " hỏi về add-in BackVer, bấm \"Always Load\". Chỉ hỏi một lần.");
            }
        }

        public void Finish(AutoResult r)
        {
            _timer.Stop();
            _bar.Visible = false;
            if (!string.IsNullOrEmpty(r.Error))
            {
                _title.Text = "Downgrade failed / Hạ version không thành công";
                _text.Text = r.Error;
                AddButton("Open log folder", () => Shell(_run.JobDir));
            }
            else
            {
                _title.Text = "Done / Xong: Revit " + _run.Target;
                _text.Text = r.Output + "\n\n" +
                    $"Native elements: {r.Native}    Kept as shapes: {r.Geometry}    Not rebuilt: {r.Failed}\n" +
                    "The model is open in Revit " + _run.Target + ". / Model đang mở trong Revit " + _run.Target + ".";
                AddButton("Show folder", () => Process.Start("explorer.exe", "/select,\"" + r.Output + "\""));
                AddButton("Open report", () => Shell(r.Report));
            }
            _buttons.Visible = true;
            if (!Visible) return;
            Activate();
        }

        void AddButton(string text, Action click)
        {
            var b = new Button { Text = text, AutoSize = true, Height = 30 };
            b.Click += (s, e) => { try { click(); } catch (Exception ex) { _text.Text = ex.Message; } };
            _buttons.Controls.Add(b);
        }

        static void Shell(string path) => Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            _timer.Dispose(); // the older Revit carries on by itself
            base.OnFormClosed(e);
        }
    }

    // ---------------------------------------------------------------- commands, one per target version

    [Transaction(TransactionMode.Manual)]
    public abstract class DowngradeCommand : IExternalCommand
    {
        protected abstract string Target { get; }

        public Result Execute(ExternalCommandData data, ref string message, ElementSet elements)
        {
            var doc = data.Application.ActiveUIDocument?.Document;
            if (doc == null || doc.IsFamilyDocument)
            {
                TaskDialog.Show("BackVer", "Open a project (.rvt) first.");
                return Result.Cancelled;
            }
            DowngradeRun run;
            try { run = DowngradeRun.Create(doc, Target); }
            catch (Exception ex) { TaskDialog.Show("BackVer", ex.Message); return Result.Cancelled; }

            var win = new DowngradeWindow(run);
            win.Show(new Owner(data.Application.MainWindowHandle));
            try
            {
                run.Start(doc, 300, win.Say);
                win.Follow();
                return Result.Succeeded;
            }
            catch (Exception ex)
            {
                win.Finish(new AutoResult { Error = ex.Message });
                return Result.Failed;
            }
        }

        class Owner : IWin32Window
        {
            public Owner(IntPtr h) { Handle = h; }
            public IntPtr Handle { get; }
        }
    }

    [Transaction(TransactionMode.Manual)] public class DowngradeTo2022 : DowngradeCommand { protected override string Target => "2022"; }
    [Transaction(TransactionMode.Manual)] public class DowngradeTo2023 : DowngradeCommand { protected override string Target => "2023"; }
    [Transaction(TransactionMode.Manual)] public class DowngradeTo2024 : DowngradeCommand { protected override string Target => "2024"; }
    [Transaction(TransactionMode.Manual)] public class DowngradeTo2025 : DowngradeCommand { protected override string Target => "2025"; }
    [Transaction(TransactionMode.Manual)] public class DowngradeTo2026 : DowngradeCommand { protected override string Target => "2026"; }
}
