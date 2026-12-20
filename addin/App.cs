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

namespace RevitBackSave
{
    public class App : IExternalApplication
    {
        public Result OnStartup(UIControlledApplication app)
        {
            const string tab = "BackSave";
            try { app.CreateRibbonTab(tab); } catch { }
            var panel = app.CreateRibbonPanel(tab, "Hạ version");
            string dll = Assembly.GetExecutingAssembly().Location;
            var b1 = new PushButtonData("BsExport", "1. Xuất gói\n(bản mới)", dll, typeof(ExportCommand).FullName)
            { ToolTip = "Chạy trong Revit bản MỚI: xuất toàn bộ mô hình đang mở ra file .rbk." };
            var b2 = new PushButtonData("BsImport", "2. Dựng lại\n(bản cũ)", dll, typeof(ImportCommand).FullName)
            { ToolTip = "Chạy trong Revit bản CŨ, trên một dự án mới tạo từ template: dựng lại mô hình từ file .rbk." };
            b1.LargeImage = Icon("export32.png"); b1.Image = Icon("export16.png");
            b2.LargeImage = Icon("import32.png"); b2.Image = Icon("import16.png");
            panel.AddItem(b1);
            panel.AddItem(b2);
            Auto.Init(app);
            return Result.Succeeded;
        }

        public Result OnShutdown(UIControlledApplication app) => Result.Succeeded;

        static System.Windows.Media.ImageSource Icon(string name)
        {
            try
            {
                var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("RevitBackSave.Resources." + name);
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
                TaskDialog.Show("BackSave", "Hãy mở một file dự án (.rvt) trước.");
                return Result.Cancelled;
            }
            string name = string.IsNullOrEmpty(doc.PathName) ? doc.Title : Path.GetFileNameWithoutExtension(doc.PathName);
            using (var dlg = new SaveFileDialog { Filter = "Gói BackSave (*.rbk)|*.rbk", FileName = name + "_R" + doc.Application.VersionNumber + ".rbk" })
            {
                if (dlg.ShowDialog() != DialogResult.OK) return Result.Cancelled;
                try
                {
                    var ex = new Exporter(doc);
                    var td0 = new TaskDialog("BackSave")
                    {
                        MainInstruction = "Chụp ảnh minh họa cho báo cáo?",
                        MainContent = "Add-in chụp ảnh từng đối tượng có thể không giữ được dạng gốc (tối đa 300 ảnh, tối đa khoảng 10 phút). " +
                                      "Mô hình gốc không bị thay đổi.",
                        CommonButtons = TaskDialogCommonButtons.Yes | TaskDialogCommonButtons.No,
                    };
                    if (td0.Show() != TaskDialogResult.Yes) ex.MaxImages = 0;
                    ex.Run(dlg.FileName, doc.Application.VersionNumber);
                    var m = ex.Model;
                    TaskDialog.Show("BackSave", $"Đã xuất: {dlg.FileName}\n\n" +
                        $"Level: {m.Levels.Count}, Grid: {m.Grids.Count}, Tường: {m.Walls.Count}, Sàn/Trần: {m.Slabs.Count}\n" +
                        $"Family instance: {m.Instances.Count}, Phòng: {m.Rooms.Count}, Đối tượng khác: {m.Others.Count}\n" +
                        $"View: {m.Views.Count}, Sheet: {m.Sheets.Count}, Schedule: {m.Schedules.Count}\n\n" +
                        "Bước tiếp theo: mở Revit bản cũ, tạo dự án mới từ template, bấm '2. Dựng lại'.");
                    return Result.Succeeded;
                }
                catch (Exception e)
                {
                    message = e.Message;
                    TaskDialog.Show("BackSave", "Xuất thất bại: " + e);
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
                TaskDialog.Show("BackSave", "Hãy tạo một dự án mới (File > New > Project) từ template của bạn rồi chạy lại.");
                return Result.Cancelled;
            }
            string pkg;
            using (var dlg = new OpenFileDialog { Filter = "Gói BackSave (*.rbk)|*.rbk" })
            {
                if (dlg.ShowDialog() != DialogResult.OK) return Result.Cancelled;
                pkg = dlg.FileName;
            }
            string lib = null;
            var ask = new TaskDialog("BackSave")
            {
                MainInstruction = "Thư viện family cho bản Revit này",
                MainContent = "Nếu có thư mục chứa các file .rfa đúng bản Revit đang mở (cùng tên family với file gốc), " +
                              "add-in sẽ tự nạp để dựng lại cửa, cửa sổ, nội thất... dạng family thật. " +
                              "Family không tìm thấy sẽ được giữ dưới dạng hình khối (DirectShape) kèm đầy đủ thông số.",
                CommonButtons = TaskDialogCommonButtons.Yes | TaskDialogCommonButtons.No,
                FooterText = "Yes = chọn thư mục, No = bỏ qua",
            };
            if (ask.Show() == TaskDialogResult.Yes)
            {
                using (var fd = new FolderBrowserDialog { Description = "Chọn thư mục thư viện family (.rfa)" })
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
                var td = new TaskDialog("BackSave")
                {
                    MainInstruction = "Dựng lại xong",
                    MainContent =
                        $"Dựng lại dạng gốc (native): {r.Native}\n" +
                        $"Giữ dạng hình khối (DirectShape): {r.Geometry}\n" +
                        $"Bỏ qua (đã có sẵn từ family cha): {r.Skipped}\n" +
                        $"Không dựng được: {r.Failed}\n" +
                        $"Thông số đã ghi: {r.ParamsSet} (lỗi: {r.ParamsFailed})\n\n" +
                        $"Báo cáo chi tiết: {reportPath}\nBáo cáo PDF có ảnh, vị trí và loại của từng đối tượng không giữ được dạng gốc.\n\n" +
                        $"Nhớ bấm Save As để lưu file .rvt ở bản {doc.Application.VersionNumber}.",
                };
                td.Show();
                return Result.Succeeded;
            }
            catch (Exception e)
            {
                message = e.Message;
                TaskDialog.Show("BackSave", "Dựng lại thất bại: " + e);
                return Result.Failed;
            }
        }
    }
}
