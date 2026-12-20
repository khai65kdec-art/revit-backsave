using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;

namespace RevitBackSave
{
    /// <summary>Reads views (cameras, sections, elevations, plans, drafting) and the project site.</summary>
    public static class ViewIO
    {
        public static BoxData Box(BoundingBoxXYZ b)
        {
            if (b == null) return null;
            var t = b.Transform ?? Transform.Identity;
            return new BoxData { Origin = Geo.P(t.Origin), BasisX = Geo.P(t.BasisX), BasisY = Geo.P(t.BasisY), BasisZ = Geo.P(t.BasisZ), Min = Geo.P(b.Min), Max = Geo.P(b.Max) };
        }

        public static BoundingBoxXYZ Box(BoxData d)
        {
            // JSON rounding leaves the axes a hair off unit length / square, which Revit rejects: rebuild them exactly.
            var z = Geo.X(d.BasisZ).Normalize();
            var x = Geo.X(d.BasisY).CrossProduct(z).Normalize();
            var y = z.CrossProduct(x).Normalize();
            var t = Transform.Identity;
            t.Origin = Geo.X(d.Origin); t.BasisX = x; t.BasisY = y; t.BasisZ = z;
            return new BoundingBoxXYZ { Transform = t, Min = Geo.X(d.Min), Max = Geo.X(d.Max) };
        }

        static readonly PlanViewPlane[] Planes = { PlanViewPlane.TopClipPlane, PlanViewPlane.CutPlane, PlanViewPlane.BottomClipPlane, PlanViewPlane.ViewDepthPlane };

        /// <summary>Null when the view type is not supported (legends, area plans, walkthroughs, images...).</summary>
        public static ViewData Export(View v, Document doc)
        {
            string kind;
            switch (v.ViewType)
            {
                case ViewType.FloorPlan: case ViewType.CeilingPlan: case ViewType.EngineeringPlan:
                    if (!(v is ViewPlan p0) || p0.GenLevel == null) return null;
                    kind = v.ViewType.ToString(); break;
                case ViewType.ThreeD: kind = "ThreeD"; break;
                case ViewType.Section: kind = "Section"; break;
                case ViewType.Elevation: kind = "Elevation"; break;
                case ViewType.Detail: kind = v is ViewSection ? "Detail" : (v is ViewPlan ? "FloorPlan" : null); break;
                case ViewType.DraftingView: kind = "DraftingView"; break;
                default: return null;
            }
            if (kind == null) return null;

            var d = new ViewData
            {
                Id = Ids.Of(v.Id), Name = v.Name, ViewType = kind,
                DisplayStyle = (int)v.DisplayStyle, DetailLevel = (int)v.DetailLevel,
                Params = Params.Read(v, doc),
            };
            try { d.Scale = v.Scale; } catch { }
            try { d.Origin = Geo.P(v.Origin); d.ViewDirection = Geo.P(v.ViewDirection); } catch { }
            if (v.ViewTemplateId != ElementId.InvalidElementId) d.Template = doc.GetElement(v.ViewTemplateId)?.Name;

            if (kind != "DraftingView")
            {
                try { d.CropActive = v.CropBoxActive; d.CropVisible = v.CropBoxVisible; d.Crop = Box(v.CropBox); } catch { }
            }
            if (v is ViewPlan vp)
            {
                d.LevelId = Ids.Of(vp.GenLevel.Id);
                try
                {
                    var r = vp.GetViewRange();
                    foreach (var pl in Planes)
                    {
                        var id = r.GetLevelId(pl);
                        var rd = new RangeData { Plane = pl.ToString(), Offset = r.GetOffset(pl), LevelId = -1 };
                        if (id == PlanViewRange.Unlimited) rd.LevelMode = "Unlimited";
                        else if (id == PlanViewRange.Current) rd.LevelMode = "Current";
                        else if (id == PlanViewRange.LevelAbove) rd.LevelMode = "Above";
                        else if (id == PlanViewRange.LevelBelow) rd.LevelMode = "Below";
                        else { rd.LevelMode = "Level"; rd.LevelId = Ids.Of(id); }
                        d.Range.Add(rd);
                    }
                }
                catch { }
            }
            if (v is View3D v3)
            {
                d.Perspective = v3.IsPerspective;
                try
                {
                    var o = v3.GetOrientation();
                    d.Eye = Geo.P(o.EyePosition); d.Up = Geo.P(o.UpDirection); d.Forward = Geo.P(o.ForwardDirection);
                }
                catch { }
                d.SectionBoxActive = v3.IsSectionBoxActive;
                if (d.SectionBoxActive) d.SectionBox = Box(v3.GetSectionBox());
                try
                {
                    var rs = v3.GetRenderingSettings();
                    d.Lighting = rs.LightingSource.ToString();
                    d.ResolutionTarget = rs.ResolutionTarget.ToString();
                    d.ResolutionValue = rs.ResolutionValue;
                }
                catch { }
            }
            try
            {
                var sun = v.SunAndShadowSettings;
                if (sun != null) { d.SunType = sun.SunAndShadowType.ToString(); d.SunParams = Params.Read(sun, doc); }
            }
            catch { }
            foreach (Category c in doc.Settings.Categories)
            {
                try { if (v.CanCategoryBeHidden(c.Id) && v.GetCategoryHidden(c.Id)) d.HiddenCategories.Add((int)Ids.Of(c.Id)); } catch { }
            }
            return d;
        }

        public static SiteData ExportSite(Document doc)
        {
            try
            {
                var s = doc.SiteLocation;
                var loc = doc.ActiveProjectLocation;
                var pos = loc.GetProjectPosition(XYZ.Zero);
                return new SiteData
                {
                    Latitude = s.Latitude, Longitude = s.Longitude, TimeZone = s.TimeZone, PlaceName = s.PlaceName,
                    EastWest = pos.EastWest, NorthSouth = pos.NorthSouth, Elevation = pos.Elevation, Angle = pos.Angle,
                    LocationName = loc.Name,
                };
            }
            catch { return null; }
        }
    }

    public partial class Importer
    {
        // Built-in view parameters that are set explicitly (or must not be copied).
        static readonly HashSet<int> ViewSkip = new HashSet<int>
        {
            (int)BuiltInParameter.VIEW_NAME, (int)BuiltInParameter.VIEW_TEMPLATE, (int)BuiltInParameter.VIEW_SCALE_PULLDOWN_METRIC,
            (int)BuiltInParameter.VIEW_SCALE_PULLDOWN_IMPERIAL, (int)BuiltInParameter.VIEW_PHASE, (int)BuiltInParameter.PLAN_VIEW_LEVEL,
            (int)BuiltInParameter.VIEWER_CROP_REGION, (int)BuiltInParameter.VIEWER_CROP_REGION_VISIBLE,
            (int)BuiltInParameter.VIEW_DEPENDENCY, (int)BuiltInParameter.VIEWER_SHEET_NUMBER, (int)BuiltInParameter.VIEWPORT_SHEET_NUMBER,
            (int)BuiltInParameter.VIEW_FAMILY_AND_TYPE_SCHEDULES, (int)BuiltInParameter.VIEW_TYPE,
        };

        void ImportSite()
        {
            var s = _m.Site;
            if (s == null) return;
            Tx("BackSave: site", () =>
            {
                var site = _doc.SiteLocation;
                site.Latitude = s.Latitude;
                site.Longitude = s.Longitude;
                try { site.TimeZone = s.TimeZone; } catch { }
                try { if (!string.IsNullOrEmpty(s.PlaceName)) site.PlaceName = s.PlaceName; } catch { }
                var loc = _doc.ActiveProjectLocation;
                loc.SetProjectPosition(XYZ.Zero, new ProjectPosition(s.EastWest, s.NorthSouth, s.Elevation, s.Angle));
                try { if (!string.IsNullOrEmpty(s.LocationName)) loc.Name = s.LocationName; } catch { }
            });
        }

        ViewFamilyType Vft(ViewFamily f) => OfClass<ViewFamilyType>().FirstOrDefault(x => x.ViewFamily == f);

        static string CleanName(string n)
        {
            foreach (var c in "{}[]|;<>?`~:\\") n = n.Replace(c.ToString(), "");
            n = n.Trim();
            return n.Length == 0 ? "View" : n;
        }

        void ImportViews()
        {
            var names = new HashSet<string>(OfClass<View>().Select(v => v.Name));
            var templates = OfClass<View>().Where(v => v.IsTemplate).GroupBy(v => v.Name).ToDictionary(g => g.Key, g => g.First().Id);
            // Plans first: elevations need a plan to host their marker.
            var order = _m.Views.OrderBy(v => v.ViewType.EndsWith("Plan") ? 0 : v.ViewType == "Elevation" ? 2 : 1);
            foreach (var v in order)
            {
                var existing = OfClass<View>().FirstOrDefault(x => !x.IsTemplate && (x.Name == v.Name || x.Name == CleanName(v.Name)) && KindOf(x) == v.ViewType);
                ElementId id = null;
                string err = null;
                bool ok = Tx("BackSave: view " + v.Name, () =>
                {
                    View nv = existing ?? CreateView(v);
                    if (existing == null)
                    {
                        string clean = CleanName(v.Name);
                        if (names.Contains(clean)) clean += " (BackSave)";
                        try { nv.Name = clean; names.Add(clean); } catch { }
                    }
                    id = nv.Id;
                });
                if (!ok || id == null)
                {
                    err = _lastError;
                    Report.Items.Add(new ReportItem { SourceId = v.Id, Category = "Views", Name = v.Name, Status = "failed", NewId = -1, Note = v.ViewType + " view not created: " + err, Image = null });
                    Report.Failed++;
                    continue;
                }
                _map[v.Id] = id;
                // Settings: each in its own transaction so one refusal does not undo the view.
                var view = (View)_doc.GetElement(id);
                var problems = new List<string>();
                void Try(string what, Action a) { if (!Tx("BackSave: view " + what, a)) problems.Add(what + " (" + _lastError + ")"); }
                if (v.Scale > 0 && !(view is View3D p3 && p3.IsPerspective) && v.ViewType != "DraftingView" || v.ViewType == "DraftingView" && v.Scale > 0)
                    Try("scale", () => view.Scale = v.Scale);
                Try("detail level", () => view.DetailLevel = (ViewDetailLevel)v.DetailLevel);
                Try("visual style", () => view.DisplayStyle = (DisplayStyle)v.DisplayStyle);
                if (view is View3D v3) Try("3D settings", () => Apply3D(v3, v));
                // Crop after the 3D camera is in place, because the crop box is expressed in the view's own coordinates.
                // An uncropped view needs no crop box: the view shows everything anyway.
                if (v.Crop != null && (v.CropActive || view is View3D pv && pv.IsPerspective))
                {
                    // Three ways, most exact first; keep the first one Revit accepts.
                    var errs = new List<string>();
                    bool done = false;
                    for (int mode = 0; mode < 3 && !done; mode++)
                    {
                        done = Tx("BackSave: view crop region", () => ApplyCrop(view, v, mode));
                        if (!done) errs.Add("try " + (mode + 1) + ": " + (mode == 0 ? _lastDetail : _lastError));
                    }
                    if (!done) problems.Add("crop region (" + string.Join(" | ", errs) + ")");
                }
                if (view is ViewPlan plan && v.Range.Count > 0) Try("view range", () => ApplyRange(plan, v));
                if (v.HiddenCategories.Count > 0) Try("visibility", () =>
                {
                    foreach (var c in v.HiddenCategories)
                    {
                        var cid = Ids.To(c);
                        try { if (view.CanCategoryBeHidden(cid)) view.SetCategoryHidden(cid, true); } catch { }
                    }
                });
                if (v.SunType != null) Try("sun settings", () =>
                {
                    var sun = view.SunAndShadowSettings;
                    if (sun == null) return;
                    if (Enum.TryParse(v.SunType, out SunAndShadowType st)) sun.SunAndShadowType = st;
                    foreach (var p in v.SunParams)
                        if (!p.ReadOnly && !Params.Skip.Contains(p.BuiltIn)) Params.Apply(Params.Find(sun, p), p, ResolveRef);
                });
                Try("view properties", () =>
                {
                    foreach (var p in v.Params)
                        if (!p.ReadOnly && !Params.Skip.Contains(p.BuiltIn) && !ViewSkip.Contains(p.BuiltIn) && p.Storage != "ElementId")
                            Params.Apply(Params.Find(view, p), p, ResolveRef);
                });
                if (v.Template != null && templates.TryGetValue(v.Template, out var tid)) Try("view template", () => view.ViewTemplateId = tid);
                Report.Items.Add(new ReportItem
                {
                    SourceId = v.Id, Category = "Views", Name = v.Name, Type = v.ViewType, Status = "native", NewId = Ids.Of(id),
                    Note = problems.Count > 0 ? "Not reproduced: " + string.Join("; ", problems) : null,
                });
                Report.Native++;
            }
        }

        static string KindOf(View x)
        {
            switch (x.ViewType)
            {
                case ViewType.ThreeD: return "ThreeD";
                case ViewType.Detail: return x is ViewSection ? "Detail" : "FloorPlan";
                default: return x.ViewType.ToString();
            }
        }

        View CreateView(ViewData v)
        {
            switch (v.ViewType)
            {
                case "FloorPlan": case "CeilingPlan": case "EngineeringPlan":
                {
                    var fam = v.ViewType == "CeilingPlan" ? ViewFamily.CeilingPlan : v.ViewType == "EngineeringPlan" ? ViewFamily.StructuralPlan : ViewFamily.FloorPlan;
                    var level = Mapped(v.LevelId) ?? throw new Exception("level missing");
                    return ViewPlan.Create(_doc, (Vft(fam) ?? Vft(ViewFamily.FloorPlan)).Id, level);
                }
                case "ThreeD":
                {
                    var vft = Vft(ViewFamily.ThreeDimensional).Id;
                    var v3 = v.Perspective ? View3D.CreatePerspective(_doc, vft) : View3D.CreateIsometric(_doc, vft);
                    if (v.Eye != null) v3.SetOrientation(new ViewOrientation3D(Geo.X(v.Eye), Geo.X(v.Up), Geo.X(v.Forward)));
                    return v3;
                }
                case "Section":
                    return ViewSection.CreateSection(_doc, (Vft(ViewFamily.Section) ?? throw new Exception("no section type")).Id, ViewIO.Box(v.Crop));
                case "Detail":
                    return ViewSection.CreateDetail(_doc, (Vft(ViewFamily.Detail) ?? throw new Exception("no detail type")).Id, ViewIO.Box(v.Crop));
                case "Elevation":
                    return CreateElevation(v);
                case "DraftingView":
                    return ViewDrafting.Create(_doc, (Vft(ViewFamily.Drafting) ?? throw new Exception("no drafting type")).Id);
            }
            throw new Exception("unsupported view type " + v.ViewType);
        }

        View CreateElevation(ViewData v)
        {
            var vft = Vft(ViewFamily.Elevation) ?? throw new Exception("no elevation type");
            var plan = OfClass<ViewPlan>().Where(p => !p.IsTemplate && p.ViewType == ViewType.FloorPlan && p.GenLevel != null)
                .OrderBy(p => p.GenLevel.Elevation).FirstOrDefault() ?? throw new Exception("no floor plan to host the elevation marker");
            var src = ViewIO.Box(v.Crop);
            var origin = new XYZ(src.Transform.Origin.X, src.Transform.Origin.Y, plan.GenLevel.Elevation);
            var marker = ElevationMarker.CreateElevationMarker(_doc, vft.Id, origin, Math.Max(1, v.Scale));
            var ev = marker.CreateElevation(_doc, plan.Id, 0);
            _doc.Regenerate();
            // Turn the marker so the new elevation looks the same way as the original.
            XYZ want = Geo.X(v.ViewDirection), have = ev.ViewDirection;
            double angle = Math.Atan2(have.X * want.Y - have.Y * want.X, have.X * want.X + have.Y * want.Y);
            if (Math.Abs(angle) > 1e-6)
            {
                ElementTransformUtils.RotateElement(_doc, marker.Id, Line.CreateBound(origin, origin + XYZ.BasisZ), angle);
                _doc.Regenerate();
            }
            // Move it so the crop box origin matches.
            var cur = ev.CropBox.Transform.Origin;
            var delta = new XYZ(src.Transform.Origin.X - cur.X, src.Transform.Origin.Y - cur.Y, 0);
            if (delta.GetLength() > 1e-6) { ElementTransformUtils.MoveElement(_doc, marker.Id, delta); _doc.Regenerate(); }
            return ev;
        }

        void ApplyCrop(View view, ViewData v, int mode)
        {
            var src = ViewIO.Box(v.Crop);
            var cur = view.CropBox;
            BoundingBoxXYZ nb;
            if (Same(src.Transform, cur.Transform)) nb = new BoundingBoxXYZ { Transform = cur.Transform, Min = src.Min, Max = src.Max };
            else
            {
                // Re-express the original crop corners in the new view's own coordinate system.
                var inv = cur.Transform.Inverse;
                var pts = new List<XYZ>();
                foreach (var x in new[] { src.Min.X, src.Max.X })
                    foreach (var y in new[] { src.Min.Y, src.Max.Y })
                        foreach (var z in new[] { src.Min.Z, src.Max.Z })
                            pts.Add(inv.OfPoint(src.Transform.OfPoint(new XYZ(x, y, z))));
                nb = new BoundingBoxXYZ
                {
                    Transform = cur.Transform,
                    Min = new XYZ(pts.Min(p => p.X), pts.Min(p => p.Y), pts.Min(p => p.Z)),
                    Max = new XYZ(pts.Max(p => p.X), pts.Max(p => p.Y), pts.Max(p => p.Z)),
                };
            }
            // Second try: keep the new view's own near/far depth and only match the 2D frame.
            // mode 1: keep the new view's own near/far depth and only match the 2D frame.
            // mode 2: the camera is already matched, so the original frame in view coordinates can be used as is.
            if (mode == 1) { nb.Min = new XYZ(nb.Min.X, nb.Min.Y, cur.Min.Z); nb.Max = new XYZ(nb.Max.X, nb.Max.Y, cur.Max.Z); }
            if (mode == 2) nb = new BoundingBoxXYZ { Transform = cur.Transform, Min = new XYZ(src.Min.X, src.Min.Y, cur.Min.Z), Max = new XYZ(src.Max.X, src.Max.Y, cur.Max.Z) };
            if (v.CropActive || view is View3D p3 && p3.IsPerspective) view.CropBoxActive = true;
            view.CropBox = nb;
            view.CropBoxActive = v.CropActive || view is View3D q3 && q3.IsPerspective;
            view.CropBoxVisible = v.CropVisible;
        }

        static bool Same(Transform a, Transform b) =>
            a.Origin.IsAlmostEqualTo(b.Origin, 1e-4) && a.BasisX.IsAlmostEqualTo(b.BasisX, 1e-6) &&
            a.BasisY.IsAlmostEqualTo(b.BasisY, 1e-6) && a.BasisZ.IsAlmostEqualTo(b.BasisZ, 1e-6);

        void ApplyRange(ViewPlan plan, ViewData v)
        {
            var r = plan.GetViewRange();
            foreach (var rd in v.Range)
            {
                if (!Enum.TryParse(rd.Plane, out PlanViewPlane pl)) continue;
                ElementId lid;
                switch (rd.LevelMode)
                {
                    case "Unlimited": lid = PlanViewRange.Unlimited; break;
                    case "Current": lid = PlanViewRange.Current; break;
                    case "Above": lid = PlanViewRange.LevelAbove; break;
                    case "Below": lid = PlanViewRange.LevelBelow; break;
                    default: lid = Mapped(rd.LevelId) ?? PlanViewRange.Current; break;
                }
                r.SetLevelId(pl, lid);
                if (rd.LevelMode != "Unlimited") r.SetOffset(pl, rd.Offset);
            }
            plan.SetViewRange(r);
        }

        void Apply3D(View3D v3, ViewData v)
        {
            if (v.Eye != null) v3.SetOrientation(new ViewOrientation3D(Geo.X(v.Eye), Geo.X(v.Up), Geo.X(v.Forward)));
            v3.IsSectionBoxActive = v.SectionBoxActive;
            if (v.SectionBoxActive && v.SectionBox != null) v3.SetSectionBox(ViewIO.Box(v.SectionBox));
            if (v.Lighting != null)
            {
                try
                {
                    var rs = v3.GetRenderingSettings();
                    if (Enum.TryParse(v.Lighting, out LightingSource ls)) rs.LightingSource = ls;
                    if (Enum.TryParse(v.ResolutionTarget, out ResolutionTarget rt)) rs.ResolutionTarget = rt;
                    v3.SetRenderingSettings(rs);
                }
                catch { }
            }
        }
    }
}
