using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Autodesk.Revit.DB;

namespace RevitBackSave
{
    /// <summary>
    /// Takes a small picture of every element that may not come back as a native element, and of
    /// every view that holds 2D items that cannot be transferred. Runs inside a transaction group
    /// that is rolled back, so the source model is left exactly as it was.
    /// </summary>
    public class Snapshots
    {
        readonly Document _doc;
        readonly PackageModel _m;
        readonly Dictionary<string, byte[]> _out;
        readonly int _max;
        readonly Action<string> _log;
        readonly Dictionary<long, long> _lostViews;
        readonly string _tmp = Path.Combine(Path.GetTempPath(), "RevitBackSave_img_" + Guid.NewGuid().ToString("N"));
        static readonly TimeSpan Budget = TimeSpan.FromMinutes(10);

        public Snapshots(Document doc, PackageModel m, Dictionary<string, byte[]> output, int max, Action<string> log, Dictionary<long, long> lostViews)
        {
            _doc = doc; _m = m; _out = output; _max = max; _log = log; _lostViews = lostViews;
        }

        public void Run()
        {
            if (_doc.IsReadOnly) { _log("images skipped: document is read-only"); return; }
            Directory.CreateDirectory(_tmp);
            var clock = Stopwatch.StartNew();
            int shots = 0;
            try
            {
                using (var tg = new TransactionGroup(_doc, "BackSave: pictures"))
                {
                    tg.Start();
                    try
                    {
                        View3D view = null;
                        var ogs = Highlight();
                        Tx(() =>
                        {
                            var vft = new FilteredElementCollector(_doc).OfClass(typeof(ViewFamilyType)).Cast<ViewFamilyType>()
                                .First(x => x.ViewFamily == ViewFamily.ThreeDimensional);
                            view = View3D.CreateIsometric(_doc, vft.Id);
                            view.DisplayStyle = DisplayStyle.ShadingWithEdges;
                            view.DetailLevel = ViewDetailLevel.Fine;
                            try { view.Name = "BackSave preview"; } catch { }
                            foreach (var bic in new[] { BuiltInCategory.OST_Levels, BuiltInCategory.OST_Grids, BuiltInCategory.OST_SectionBox, BuiltInCategory.OST_ProjectBasePoint, BuiltInCategory.OST_SharedBasePoint })
                            {
                                try { view.SetCategoryHidden(new ElementId(bic), true); } catch { }
                            }
                        });

                        // 1) elements, most likely to need a picture first
                        var candidates = _m.Others.Cast<ElementData>()
                            .Concat(_m.Walls.Where(w => !w.NativeOk))
                            .Concat(_m.Slabs.Where(x => !x.NativeOk))
                            .Concat(_m.Instances.Where(x => !x.NativeOk))
                            .Concat(_m.Instances.Where(x => x.NativeOk))
                            .Where(d => d.Center != null && d.Size != null)
                            .ToList();
                        ElementId previous = null;
                        foreach (var d in candidates)
                        {
                            if (shots >= _max || clock.Elapsed > Budget) break;
                            var id = Ids.To(d.Id);
                            if (_doc.GetElement(id) == null) continue;
                            bool ok = Tx(() =>
                            {
                                if (previous != null) view.SetElementOverrides(previous, new OverrideGraphicSettings());
                                double r = Math.Max(1.5, Math.Max(d.Size[0], Math.Max(d.Size[1], d.Size[2])) * 0.6);
                                var c = Geo.X(d.Center);
                                view.SetSectionBox(new BoundingBoxXYZ { Min = c - new XYZ(r, r, r), Max = c + new XYZ(r, r, r) });
                                view.SetElementOverrides(id, ogs);
                            });
                            previous = id;
                            if (!ok) continue;
                            var png = Export(view.Id, "e" + d.Id, 360);
                            if (png == null) continue;
                            d.Image = "images/" + d.Id + ".png";
                            _out[d.Image] = png;
                            shots++;
                        }

                        // 2) views that contain items which cannot be transferred
                        var byView = _m.Lost.GroupBy(l => _lostViews.TryGetValue(l.Id, out var v) ? v : -1).Where(g => g.Key > 0);
                        int viewShots = 0;
                        foreach (var g in byView)
                        {
                            if (viewShots >= 40 || clock.Elapsed > Budget) break;
                            if (!(_doc.GetElement(Ids.To(g.Key)) is View v) || !v.CanBePrinted || v.IsTemplate) continue;
                            var png = Export(v.Id, "v" + g.Key, 900);
                            if (png == null) continue;
                            string key = "images/view_" + g.Key + ".png";
                            _out[key] = png;
                            foreach (var item in g) item.Image = key;
                            viewShots++;
                        }
                        _log($"pictures: {shots} elements, {viewShots} views, {clock.Elapsed.TotalSeconds:0}s");
                    }
                    finally { tg.RollBack(); }
                }
            }
            catch (Exception ex) { _log("pictures stopped: " + ex.Message); }
            finally { try { Directory.Delete(_tmp, true); } catch { } }
        }

        OverrideGraphicSettings Highlight()
        {
            var red = new Color(230, 30, 30);
            var o = new OverrideGraphicSettings();
            o.SetProjectionLineColor(red);
            o.SetProjectionLineWeight(6);
            var solid = new FilteredElementCollector(_doc).OfClass(typeof(FillPatternElement)).Cast<FillPatternElement>()
                .FirstOrDefault(f => f.GetFillPattern().IsSolidFill);
            if (solid != null)
            {
                o.SetSurfaceForegroundPatternId(solid.Id);
                o.SetSurfaceForegroundPatternColor(red);
                o.SetCutForegroundPatternId(solid.Id);
                o.SetCutForegroundPatternColor(red);
            }
            return o;
        }

        bool Tx(Action a)
        {
            using (var t = new Transaction(_doc, "BackSave picture"))
            {
                t.Start();
                try { a(); return t.Commit() == TransactionStatus.Committed; }
                catch { if (t.GetStatus() == TransactionStatus.Started) t.RollBack(); return false; }
            }
        }

        byte[] Export(ElementId viewId, string prefix, int pixels)
        {
            try
            {
                var opt = new ImageExportOptions
                {
                    ZoomType = ZoomFitType.FitToPage,
                    PixelSize = pixels,
                    FitDirection = FitDirectionType.Horizontal,
                    ImageResolution = ImageResolution.DPI_72,
                    HLRandWFViewsFileType = ImageFileType.PNG,
                    ShadowViewsFileType = ImageFileType.PNG,
                    ExportRange = ExportRange.SetOfViews,
                    FilePath = Path.Combine(_tmp, prefix),
                };
                opt.SetViewsAndSheets(new List<ElementId> { viewId });
                _doc.ExportImage(opt);
                var file = Directory.GetFiles(_tmp, prefix + "*.png").FirstOrDefault();
                if (file == null) return null;
                var bytes = File.ReadAllBytes(file);
                File.Delete(file);
                return bytes;
            }
            catch { return null; }
        }
    }
}
