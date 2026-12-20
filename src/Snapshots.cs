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
                        // Ghost is set per element, not per category: an element override cannot switch off a
                        // category's halftone or transparency, so the subject would stay pale.
                        Tx(() =>
                        {
                            var ghost = Ghost();
                            foreach (var e in new FilteredElementCollector(_doc, view.Id).WhereElementIsNotElementType())
                            {
                                if (e.Category == null || e.Category.CategoryType != CategoryType.Model) continue;
                                try { view.SetElementOverrides(e.Id, ghost); } catch { }
                            }
                        });

                        // 1) One picture per family type: every element of the group in red together.
                        var candidates = _m.Others.Cast<ElementData>()
                            .Concat(_m.Walls.Where(w => !w.NativeOk))
                            .Concat(_m.Slabs.Where(x => !x.NativeOk))
                            .Concat(_m.Instances)
                            .Where(d => d.Center != null && d.Size != null && _doc.GetElement(Ids.To(d.Id)) != null)
                            .ToList();
                        var groups = candidates.GroupBy(d => Key(d.Category, d.Family, d.Type)).OrderByDescending(g => g.Count()).ToList();
                        foreach (var g in groups)
                        {
                            if (shots >= _max || clock.Elapsed > Budget) break;
                            var members = g.ToList();
                            byte[] png = null;
                            Scoped(() =>
                            {
                                bool ok = Tx(() =>
                                {
                                    var min = new XYZ(members.Min(d => d.Center[0] - d.Size[0] / 2), members.Min(d => d.Center[1] - d.Size[1] / 2), members.Min(d => d.Center[2] - d.Size[2] / 2));
                                    var max = new XYZ(members.Max(d => d.Center[0] + d.Size[0] / 2), members.Max(d => d.Center[1] + d.Size[1] / 2), members.Max(d => d.Center[2] + d.Size[2] / 2));
                                    var pad = Math.Max(4.0, (max - min).GetLength() * 0.15);
                                    view.SetSectionBox(new BoundingBoxXYZ { Min = min - new XYZ(pad, pad, pad), Max = max + new XYZ(pad, pad, pad) });
                                    var red = Highlight();
                                    foreach (var d in members)
                                    {
                                        var el = _doc.GetElement(Ids.To(d.Id));
                                        view.SetElementOverrides(el.Id, red);
                                        // Glass keeps its material transparency whatever the override says, so make the
                                        // subject's own materials opaque for this one picture (rolled back right after).
                                        foreach (var mid in el.GetMaterialIds(false))
                                            if (_doc.GetElement(mid) is Material mat && mat.Transparency > 0)
                                                try { mat.Transparency = 0; } catch { }
                                    }
                                });
                                if (ok) png = Export(view.Id, "g" + shots, 900);
                            });
                            if (png == null) continue;
                            string key = "images/g" + shots + ".png";
                            _out[key] = png;
                            foreach (var d in members) d.Image = key;
                            shots++;
                        }

                        // 2) 2D items, also one picture per type: the view holding most of them, all of them in red.
                        int viewShots = 0;
                        var twoD = _m.Lost.Where(l => _lostViews.TryGetValue(l.Id, out var lv) && lv > 0)
                            .Select(l => (Key: Key(l.Category, l.Family, l.Type), l.Id, ViewId: _lostViews[l.Id], Set: (Action<string>)(k => l.Image = k)))
                            .Concat(_m.Annotations.Where(x => x.Kind == "Tag" || x.Kind == "Detail" || x.Kind == "RoomTag")
                                .Select(x => (Key: Key(x.Category, x.FamilyName, x.TypeName), x.Id, ViewId: x.ViewId, Set: (Action<string>)(k => x.Image = k))))
                            .GroupBy(x => x.Key).ToList();
                        foreach (var g in twoD)
                        {
                            if (viewShots >= 150 || clock.Elapsed > Budget) break;
                            var best = g.GroupBy(x => x.ViewId).OrderByDescending(v => v.Count()).First();
                            var v = _doc.GetElement(Ids.To(best.Key)) as View;
                            if (v == null || v.IsTemplate || !v.CanBePrinted || v is View3D) continue;
                            // Items a red override cannot show (sun path, work plane grid) or that are views themselves.
                            var first = _doc.GetElement(Ids.To(best.First().Id));
                            if (first == null || first is View || NoPicture.Contains(first.Category?.Name ?? "")) continue;
                            var els = best.Select(x => _doc.GetElement(Ids.To(x.Id))).Where(e => e != null).ToList();
                            if (els.Count == 0) continue;
                            byte[] png = null;
                            Scoped(() =>
                            {
                                Tx(() => Mark(v, els.Select(e => e.Id).ToList(), new List<ElementId>()));
                                Tx(() => CropAround(v, els));
                                png = Export(v.Id, "a" + viewShots, 1200);
                            });
                            if (png == null) continue;
                            string key = "images/a" + viewShots + ".png";
                            _out[key] = png;
                            foreach (var x in g) x.Set(key);
                            viewShots++;
                        }

                        // 3) One overview plan per level: red = cannot be transferred, orange = kept as a shape.
                        int levelShots = 0;
                        var plans = new FilteredElementCollector(_doc).OfClass(typeof(ViewPlan)).Cast<ViewPlan>()
                            .Where(p => !p.IsTemplate && p.CanBePrinted && p.ViewType == ViewType.FloorPlan && p.GenLevel != null).ToList();
                        foreach (var lvl in _m.Levels)
                        {
                            if (clock.Elapsed > Budget) break;
                            // Prefer the plan named like the level, avoid site plans (small and rotated).
                            var plan = plans.Where(p => Ids.Of(p.GenLevel.Id) == lvl.Id)
                                .OrderBy(p => p.Name == lvl.Name ? 0 : p.Name.IndexOf("site", StringComparison.OrdinalIgnoreCase) >= 0 ? 2 : 1)
                                .ThenBy(p => p.Name.Length).FirstOrDefault();
                            if (plan == null) continue;
                            var red = _m.Lost.Where(l => l.LevelName == lvl.Name || _lostViews.TryGetValue(l.Id, out var lv) && lv == Ids.Of(plan.Id))
                                .Select(l => Ids.To(l.Id)).ToList();
                            var orange = _m.Others.Cast<ElementData>().Concat(_m.Walls.Where(w => !w.NativeOk)).Concat(_m.Slabs.Where(x => !x.NativeOk))
                                .Concat(_m.Instances.Where(x => !x.NativeOk))
                                .Where(d => d.LevelName == lvl.Name).Select(d => Ids.To(d.Id)).ToList();
                            if (red.Count + orange.Count == 0) continue;
                            byte[] png = null;
                            Scoped(() =>
                            {
                                Tx(() => Mark(plan, red, orange));
                                png = Export(plan.Id, "l" + levelShots, 1600);
                            });
                            if (png == null) continue;
                            string key = "images/level" + levelShots + ".png";
                            _out[key] = png;
                            _m.LevelImages.Add(new LevelImage { Level = lvl.Name, View = plan.Name, Image = key, Red = red.Count, Orange = orange.Count });
                            levelShots++;
                        }
                        _log($"pictures: {shots} type groups, {viewShots} 2D groups, {levelShots} level plans, {clock.Elapsed.TotalSeconds:0}s");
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

        static readonly HashSet<string> NoPicture = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Sun Path", "Work Plane Grid", "Raster Images" };

        static string Key(string cat, string fam, string type) => (cat ?? "") + "|" + (fam ?? "") + "|" + (type ?? "");

        /// <summary>Everything else halftone; red and orange items drawn strong and filled.</summary>
        void Mark(View v, List<ElementId> red, List<ElementId> orange)
        {
            var half = new OverrideGraphicSettings();
            half.SetHalftone(true);
            var strong = new HashSet<long>(red.Concat(orange).Select(Ids.Of));
            foreach (var e in new FilteredElementCollector(_doc, v.Id).WhereElementIsNotElementType())
                if (!strong.Contains(Ids.Of(e.Id))) try { v.SetElementOverrides(e.Id, half); } catch { }
            var solid = SolidFill();
            OverrideGraphicSettings Paint(Color c)
            {
                var o = new OverrideGraphicSettings();
                o.SetProjectionLineColor(c); o.SetProjectionLineWeight(10);
                o.SetCutLineColor(c); o.SetCutLineWeight(10);
                if (solid != null)
                {
                    o.SetSurfaceForegroundPatternId(solid.Id); o.SetSurfaceForegroundPatternColor(c);
                    o.SetCutForegroundPatternId(solid.Id); o.SetCutForegroundPatternColor(c);
                }
                return o;
            }
            var o1 = Paint(new Color(245, 140, 20));
            foreach (var id in orange) try { v.SetElementOverrides(id, o1); } catch { }
            var o2 = Paint(new Color(230, 30, 30));
            foreach (var id in red) try { v.SetElementOverrides(id, o2); } catch { }
        }

        void CropAround(View v, List<Element> els)
        {
            var boxes = els.Select(e => e.get_BoundingBox(v)).Where(b => b != null).ToList();
            if (boxes.Count == 0) return;
            var bb = new BoundingBoxXYZ
            {
                Min = new XYZ(boxes.Min(b => b.Min.X), boxes.Min(b => b.Min.Y), boxes.Min(b => b.Min.Z)),
                Max = new XYZ(boxes.Max(b => b.Max.X), boxes.Max(b => b.Max.Y), boxes.Max(b => b.Max.Z)),
            };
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
