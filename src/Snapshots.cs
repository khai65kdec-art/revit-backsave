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
                        // Everything in the view is greyed and see-through; only the subject is solid red.
                        // Ghost is set per element, not per category: an element override cannot switch off a
                        // category's halftone or transparency, so the subject would stay pale. Replacing the
                        // subject's own element override with solid red gives a clean, opaque highlight.
                        Tx(() =>
                        {
                            var ghost = Ghost();
                            foreach (var e in new FilteredElementCollector(_doc, view.Id).WhereElementIsNotElementType())
                            {
                                if (e.Category == null || e.Category.CategoryType != CategoryType.Model) continue;
                                try { view.SetElementOverrides(e.Id, ghost); } catch { }
                            }
                        });
                        foreach (var d in candidates)
                        {
                            if (shots >= _max || clock.Elapsed > Budget) break;
                            var id = Ids.To(d.Id);
                            if (_doc.GetElement(id) == null) continue;
                            byte[] png = null;
                            Scoped(() =>
                            {
                                bool ok = Tx(() =>
                                {
                                    double r = Math.Max(4.0, Math.Max(d.Size[0], Math.Max(d.Size[1], d.Size[2])) * 1.2);
                                    var c = Geo.X(d.Center);
                                    view.SetSectionBox(new BoundingBoxXYZ { Min = c - new XYZ(r, r, r), Max = c + new XYZ(r, r, r) });
                                    view.SetElementOverrides(id, ogs);
                                    // Glass keeps its material transparency in shaded mode whatever the override says.
                                    // Hidden line draws it opaque, so the red fill shows; the ghosting still applies.
                                    if (Glassy(_doc.GetElement(id))) view.DisplayStyle = DisplayStyle.HLR;
                                });
                                if (ok) png = Export(view.Id, "e" + d.Id, 420);
                            });
                            if (png == null) continue;
                            d.Image = "images/" + d.Id + ".png";
                            _out[d.Image] = png;
                            shots++;
                        }

                        // 2) 2D items: the view that holds them, cropped around the item, item in red, rest halftone.
                        int viewShots = 0;
                        var twoD = _m.Lost.Where(l => _lostViews.TryGetValue(l.Id, out var lv) && lv > 0)
                            .Select(l => (l.Id, _lostViews[l.Id], (Action<string>)(k => l.Image = k)))
                            .Concat(_m.Annotations.Where(x => x.Kind == "Tag" || x.Kind == "Detail" || x.Kind == "RoomTag")
                                .Select(x => (x.Id, x.ViewId, (Action<string>)(k => x.Image = k))))
                            .ToList();
                        foreach (var (itemId, viewId, setImage) in twoD)
                        {
                            if (viewShots >= 150 || clock.Elapsed > Budget) break;
                            var v = _doc.GetElement(Ids.To(viewId)) as View;
                            var el = _doc.GetElement(Ids.To(itemId));
                            if (v == null || el == null || v.IsTemplate || !v.CanBePrinted) continue;
                            byte[] png = null;
                            Scoped(() =>
                            {
                                Tx(() =>
                                {
                                    var half = new OverrideGraphicSettings();
                                    half.SetHalftone(true);
                                    foreach (var e in new FilteredElementCollector(_doc, v.Id).WhereElementIsNotElementType())
                                        if (e.Id != el.Id) try { v.SetElementOverrides(e.Id, half); } catch { }
                                    var red = new OverrideGraphicSettings();
                                    var rc = new Color(230, 30, 30);
                                    red.SetProjectionLineColor(rc);
                                    red.SetProjectionLineWeight(10);
                                    var solid = SolidFill();
                                    if (solid != null) { red.SetSurfaceForegroundPatternId(solid.Id); red.SetSurfaceForegroundPatternColor(rc); }
                                    v.SetElementOverrides(el.Id, red);
                                });
                                Tx(() => CropAround(v, el));
                                png = Export(v.Id, "a" + itemId, 700);
                            });
                            if (png == null) continue;
                            string key = "images/a" + itemId + ".png";
                            _out[key] = png;
                            setImage(key);
                            viewShots++;
                        }
                        _log($"pictures: {shots} elements, {viewShots} 2D items, {clock.Elapsed.TotalSeconds:0}s");
                    }
                    finally { tg.RollBack(); }
                }
            }
            catch (Exception ex) { _log("pictures stopped: " + ex.Message); }
            finally { try { Directory.Delete(_tmp, true); } catch { } }
        }

        void Scoped(Action a)
        {
            using (var g = new TransactionGroup(_doc, "BackSave: one picture"))
            {
                g.Start();
                try { a(); } finally { g.RollBack(); }
            }
        }

        OverrideGraphicSettings Ghost()
        {
            var grey = new Color(200, 200, 200);
            var o = new OverrideGraphicSettings();
            o.SetHalftone(true);
            o.SetSurfaceTransparency(70);
            o.SetProjectionLineColor(grey);
            o.SetCutLineColor(grey);
            var solid = SolidFill();
            if (solid != null)
            {
                o.SetSurfaceForegroundPatternId(solid.Id);
                o.SetSurfaceForegroundPatternColor(grey);
                o.SetCutForegroundPatternId(solid.Id);
                o.SetCutForegroundPatternColor(grey);
            }
            return o;
        }

        FillPatternElement SolidFill() => new FilteredElementCollector(_doc).OfClass(typeof(FillPatternElement)).Cast<FillPatternElement>()
            .FirstOrDefault(f => f.GetFillPattern().IsSolidFill);

        void CropAround(View v, Element el)
        {
            var bb = el.get_BoundingBox(v);
            if (bb == null) return;
            BoundingBoxXYZ crop;
            try { crop = v.CropBox; } catch { return; }
            if (crop == null) return;
            var inv = crop.Transform.Inverse;
            var a = inv.OfPoint(bb.Min); var b = inv.OfPoint(bb.Max);
            double margin = Math.Max(Math.Max(Math.Abs(b.X - a.X), Math.Abs(b.Y - a.Y)) * 1.5, v.Scale * 0.08); // about 25 mm on paper
            var nb = new BoundingBoxXYZ
            {
                Transform = crop.Transform,
                Min = new XYZ(Math.Min(a.X, b.X) - margin, Math.Min(a.Y, b.Y) - margin, crop.Min.Z),
                Max = new XYZ(Math.Max(a.X, b.X) + margin, Math.Max(a.Y, b.Y) + margin, crop.Max.Z),
            };
            v.CropBoxActive = true;
            v.CropBox = nb;
            v.CropBoxVisible = false;
        }

        static bool Glassy(Element e)
        {
            var c = e?.Category?.Id;
            if (c == null) return false;
            long v = Ids.Of(c);
            return v == (long)BuiltInCategory.OST_CurtainWallPanels || v == (long)BuiltInCategory.OST_Windows
                || v == (long)BuiltInCategory.OST_Doors && (e.Name ?? "").IndexOf("glass", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        OverrideGraphicSettings Highlight()
        {
            var red = new Color(230, 30, 30);
            var o = new OverrideGraphicSettings();
            o.SetHalftone(false);
            o.SetSurfaceTransparency(0);
            o.SetProjectionLineColor(red);
            o.SetProjectionLineWeight(6);
            var solid = SolidFill();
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
