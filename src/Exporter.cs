using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Architecture;

namespace RevitBackVer
{
    /// <summary>Runs in the NEWER Revit. Reads the open model and writes a .rbk package.</summary>
    public class Exporter
    {
        readonly Document _doc;
        readonly PackageModel _m = new PackageModel();
        readonly Dictionary<string, byte[]> _geom = new Dictionary<string, byte[]>();
        readonly HashSet<long> _materials = new HashSet<long>();
        readonly HashSet<long> _hostTypes = new HashSet<long>();
        readonly HashSet<long> _handled = new HashSet<long>();
        readonly Dictionary<string, int> _notMigrated = new Dictionary<string, int>();

        // Categories that never carry model data worth rebuilding as geometry.
        static readonly HashSet<BuiltInCategory> SkipCats = new HashSet<BuiltInCategory>
        {
            BuiltInCategory.OST_Cameras, BuiltInCategory.OST_SketchLines, BuiltInCategory.OST_Rooms,
            BuiltInCategory.OST_Areas, BuiltInCategory.OST_MEPSpaces, BuiltInCategory.OST_Levels,
            BuiltInCategory.OST_Grids, BuiltInCategory.OST_IOSModelGroups, BuiltInCategory.OST_RvtLinks,
            BuiltInCategory.OST_ProjectBasePoint, BuiltInCategory.OST_SharedBasePoint,
            BuiltInCategory.OST_SitePoint, BuiltInCategory.OST_Viewers, BuiltInCategory.OST_SectionBox,
            BuiltInCategory.OST_Matchline, BuiltInCategory.OST_PointClouds, BuiltInCategory.OST_ReferenceLines,
            BuiltInCategory.OST_CLines, BuiltInCategory.OST_VolumeOfInterest,
        };

        // Families that can only exist inside their host system (rebuilt as geometry).
        static readonly HashSet<BuiltInCategory> GeometryOnlyInstanceCats = new HashSet<BuiltInCategory>
        {
            BuiltInCategory.OST_CurtainWallPanels, BuiltInCategory.OST_CurtainWallMullions,
            BuiltInCategory.OST_StairsRailing, BuiltInCategory.OST_RailingSupport, BuiltInCategory.OST_RailingTermination,
        };

        public Exporter(Document doc) { _doc = doc; }

        public PackageModel Model => _m;
        public int MaxImages = 300;
        public TimeSpan ImageBudget = TimeSpan.FromMinutes(10);
        public Action<string> Log = _ => { };
        readonly Dictionary<string, byte[]> _images = new Dictionary<string, byte[]>();

        public void Run(string path, string revitVersion)
        {
            _m.SourceFile = string.IsNullOrEmpty(_doc.PathName) ? _doc.Title : Path.GetFileName(_doc.PathName);
            _m.SourceRevitVersion = revitVersion;
            _m.ExportedAt = DateTime.Now.ToString("s");
            _m.SourceWorkshared = _doc.IsWorkshared;
            _m.ProjectInfo = Params.Read(_doc.ProjectInformation, _doc);
            _m.Site = ViewIO.ExportSite(_doc);

            ExportLevels();
            ExportGrids();
            ExportWalls();
            ExportSlabs();
            ExportInstances();
            ExportRooms();
            ExportOthers();
            ExportViews();
            ExportMaterials();
            ExportHostTypes();
            CountNotMigrated();
            if (MaxImages > 0) Log("Taking pictures for the report...");
            if (MaxImages > 0) new Snapshots(_doc, _m, _images, MaxImages, Log, _lostViews) { Budget = ImageBudget }.Run();

            if (File.Exists(path)) File.Delete(path);
            using (var zip = ZipFile.Open(path, ZipArchiveMode.Create))
            {
                var entry = zip.CreateEntry("model.json", CompressionLevel.Optimal);
                using (var s = entry.Open()) Json.Write(s, _m);
                foreach (var kv in _images)
                {
                    var ie = zip.CreateEntry(kv.Key, CompressionLevel.NoCompression);
                    using (var s = ie.Open()) s.Write(kv.Value, 0, kv.Value.Length);
                }
                foreach (var kv in _geom)
                {
                    var ge = zip.CreateEntry("geom/" + kv.Key + ".bin", CompressionLevel.Optimal);
                    using (var s = ge.Open()) s.Write(kv.Value, 0, kv.Value.Length);
                }
            }
        }

        // ---------------------------------------------------------------- helpers

        T Base<T>(Element e, T d) where T : ElementData
        {
            d.Id = Ids.Of(e.Id);
            d.UniqueId = e.UniqueId;
            d.CategoryId = e.Category != null ? (int)Ids.Of(e.Category.Id) : 0;
            d.Category = e.Category?.Name ?? "";
            d.Name = e.Name;
            d.Params = Params.Read(e, _doc);
            if (_doc.IsWorkshared)
            {
                try { d.Workset = _doc.GetWorksetTable().GetWorkset(e.WorksetId)?.Name; } catch { }
            }
            NoteMaterials(d.Params);
            _handled.Add(d.Id);
            Describe(e, out d.Family, out d.Type, out d.LevelName, out d.Center, out d.Size);
            return d;
        }

        void SaveGeometry(Element e, ElementData d)
        {
            StoreGeometry(d, GeometryIO.Extract(e, _doc));
        }

        void StoreGeometry(ElementData d, List<MeshPart> parts)
        {
            if (parts.Count == 0) return;
            foreach (var p in parts) NoteMaterialName(p.Material);
            _geom[d.Id.ToString()] = GeometryIO.Write(parts);
            d.HasGeometry = true;
        }

        readonly HashSet<string> _materialNames = new HashSet<string>();
        void NoteMaterialName(string n) { if (!string.IsNullOrEmpty(n)) _materialNames.Add(n); }

        void NoteMaterials(List<ParamData> ps)
        {
            foreach (var p in ps)
                if (p.Storage == "ElementId" && p.I > 0 && _doc.GetElement(Ids.To(p.I)) is Material) _materials.Add(p.I);
        }

        double Dbl(Element e, BuiltInParameter bip)
        {
            var p = e.get_Parameter(bip);
            return p != null && p.HasValue ? p.AsDouble() : 0;
        }

        long Id(Element e, BuiltInParameter bip)
        {
            var p = e.get_Parameter(bip);
            return p != null && p.HasValue ? Ids.Of(p.AsElementId()) : -1;
        }

        IEnumerable<T> All<T>() where T : Element =>
            new FilteredElementCollector(_doc).OfClass(typeof(T)).WhereElementIsNotElementType().Cast<T>();

        // ---------------------------------------------------------------- sections

        void ExportLevels()
        {
            foreach (var l in All<Level>())
                _m.Levels.Add(Base(l, new LevelData { Elevation = l.Elevation }));
        }

        void ExportGrids()
        {
            foreach (var g in All<Grid>())
            {
                var c = Geo.Curve(g.Curve);
                if (c == null) { Lose(g, "Multi-segment grid is not rebuilt"); continue; }
                _m.Grids.Add(Base(g, new GridData { Curve = c }));
            }
        }

        readonly Dictionary<long, double[]> _holes = new Dictionary<long, double[]>();

        void ExportWalls()
        {
            var openings = All<Opening>().Where(o => o.Host is Wall && o.IsRectBoundary)
                .ToLookup(o => Ids.Of(o.Host.Id), o => (Id: Ids.Of(o.Id), Rect: Geo.P(o.BoundaryRect[0]).Concat(Geo.P(o.BoundaryRect[1])).ToArray()));
            var outlines = new WallProfiles(_doc, Log);
            var profiles = outlines.Read(All<Wall>().ToList(), openings.SelectMany(g => g.Select(o => Ids.To(o.Id))));
            foreach (var h in outlines.Holes) _holes[h.Key] = h.Value;
            foreach (var w in All<Wall>())
            {
                var wt = w.WallType;
                if (wt.Kind == WallKind.Stacked) { _handled.Add(Ids.Of(w.Id)); continue; } // members are exported as normal walls
                var d = Base(w, new WallData
                {
                    TypeId = Ids.Of(wt.Id),
                    LevelId = Id(w, BuiltInParameter.WALL_BASE_CONSTRAINT),
                    Height = Dbl(w, BuiltInParameter.WALL_USER_HEIGHT_PARAM),
                    BaseOffset = Dbl(w, BuiltInParameter.WALL_BASE_OFFSET),
                    TopLevelId = Id(w, BuiltInParameter.WALL_HEIGHT_TYPE),
                    TopOffset = Dbl(w, BuiltInParameter.WALL_TOP_OFFSET),
                    Flipped = w.Flipped,
                    Structural = w.get_Parameter(BuiltInParameter.WALL_STRUCTURAL_SIGNIFICANT)?.AsInteger() == 1,
                    LocationLine = w.get_Parameter(BuiltInParameter.WALL_KEY_REF_PARAM)?.AsInteger() ?? 0,
                });
                d.Curve = Geo.Curve((w.Location as LocationCurve)?.Curve);
                d.NativeOk = d.Curve != null && wt.Kind == WallKind.Basic && d.LevelId > 0;
                if (wt.Kind == WallKind.Curtain) d.Note = "Curtain wall: panels and mullions rebuilt as geometry";
                else if (d.Curve == null) d.Note = "Wall curve type not supported (ellipse/spline)";
                if (d.NativeOk)
                {
                    d.Volume = Geo.Volume(w);
                    d.Facing = Geo.P(w.Orientation);
                    if (profiles.TryGetValue(d.Id, out var profile)) d.Profile = profile;
                    d.Sketch = WallProfiles.Sketch(w);
                    if (outlines.GrossVolumes.TryGetValue(d.Id, out var gross)) d.GrossVolume = gross;
                }
                if (d.NativeOk)
                {
                    d.Openings = new List<double[]>();
                    foreach (var o in openings[d.Id])
                    {
                        d.Openings.Add(o.Rect);
                        _handled.Add(o.Id);
                    }
                }
                if (d.NativeOk) _hostTypes.Add(d.TypeId);
                if (wt.Kind != WallKind.Curtain) SaveGeometry(w, d);
                _m.Walls.Add(d);
            }
        }

        void ExportSlabs()
        {
            foreach (var f in All<Floor>()) ExportSlab(f, "Floor", f.FloorType.Id, f.SketchId, BuiltInParameter.FLOOR_HEIGHTABOVELEVEL_PARAM);
            foreach (var c in All<Ceiling>()) ExportSlab(c, "Ceiling", c.GetTypeId(), c.SketchId, BuiltInParameter.CEILING_HEIGHTABOVELEVEL_PARAM);
        }

        void ExportSlab(Element e, string kind, ElementId typeId, ElementId sketchId, BuiltInParameter offsetParam)
        {
            var d = Base(e, new SlabData
            {
                Kind = kind,
                TypeId = Ids.Of(typeId),
                LevelId = Ids.Of(e.LevelId),
                Offset = Dbl(e, offsetParam),
            });
            bool ok = true;
            var sketch = _doc.GetElement(sketchId) as Sketch;
            if (sketch == null) ok = false;
            else
            {
                foreach (CurveArray arr in sketch.Profile)
                {
                    var loop = new List<CurveData>();
                    foreach (Curve c in arr)
                    {
                        var cd = Geo.Curve(c);
                        if (cd == null) { ok = false; break; }
                        loop.Add(cd);
                    }
                    d.Loops.Add(loop);
                }
            }
            // Slope arrows / shape edits are not reproduced natively.
            if (e is Floor fl)
            {
                try
                {
                    #if REVIT2022 || REVIT2023 || REVIT2024
                    var editor = fl.SlabShapeEditor;
#else
                    var editor = fl.GetSlabShapeEditor();
#endif
                    if (editor != null && editor.IsEnabled) { ok = false; d.Note = "Shape-edited floor rebuilt as geometry"; }
                }
                catch { }
            }
            d.NativeOk = ok && d.LevelId > 0;
            if (d.NativeOk) { _hostTypes.Add(d.TypeId); d.Volume = Geo.Volume(e); }
            SaveGeometry(e, d);
            _m.Slabs.Add(d);
        }

        void ExportInstances()
        {
            foreach (var fi in All<FamilyInstance>())
            {
                if (fi.Category == null) continue;
                var bic = (BuiltInCategory)(int)Ids.Of(fi.Category.Id);
                if (SkipCats.Contains(bic)) continue;
                if (fi.Category.CategoryType != CategoryType.Model) continue;
                if (fi.ViewSpecific) continue; // detail components: counted as 2D
                var sym = fi.Symbol;
                var d = Base(fi, new InstanceData
                {
                    FamilyName = sym.Family.Name,
                    TypeName = sym.Name,
                    InPlace = sym.Family.IsInPlace,
                    LevelId = Ids.Of(fi.LevelId),
                    HostId = fi.Host != null ? Ids.Of(fi.Host.Id) : -1,
                    SuperComponentId = fi.SuperComponent != null ? Ids.Of(fi.SuperComponent.Id) : -1,
                    FacingFlipped = fi.FacingFlipped,
                    HandFlipped = fi.HandFlipped,
                    Mirrored = fi.Mirrored,
                    StructuralType = fi.StructuralType.ToString(),
                    TypeParams = Params.Read(sym, _doc),
                });
                if (d.LevelId < 0) d.LevelId = Id(fi, BuiltInParameter.FAMILY_LEVEL_PARAM);
                if (d.LevelId < 0) d.LevelId = Id(fi, BuiltInParameter.INSTANCE_REFERENCE_LEVEL_PARAM);
                if (fi.Location is LocationPoint lp)
                {
                    d.Point = Geo.P(lp.Point);
                    try { d.Rotation = lp.Rotation; } catch { }
                }
                else if (fi.Location is LocationCurve lc) d.Curve = Geo.Curve(lc.Curve);
                d.NativeOk = !d.InPlace && !GeometryOnlyInstanceCats.Contains(bic) && (d.Point != null || d.Curve != null);
                if (d.NativeOk) d.Volume = Geo.Volume(fi);
                if (_holes.TryGetValue(d.Id, out var hole)) d.Hole = hole;
                SaveGeometry(fi, d);
                _m.Instances.Add(d);
            }
        }

        void ExportRooms()
        {
            foreach (var r in new FilteredElementCollector(_doc).OfCategory(BuiltInCategory.OST_Rooms).WhereElementIsNotElementType().OfType<Room>())
            {
                if (r.Location is not LocationPoint lp || r.Area <= 0) { Lose(r, "Room is not placed or not enclosed"); continue; }
                _m.Rooms.Add(Base(r, new RoomData
                {
                    LevelId = Ids.Of(r.LevelId),
                    Point = Geo.P(lp.Point),
                    Number = r.Number,
                    RoomName = r.get_Parameter(BuiltInParameter.ROOM_NAME)?.AsString(),
                }));
            }
        }

        void ExportOthers()
        {
            var col = new FilteredElementCollector(_doc).WhereElementIsNotElementType().WhereElementIsViewIndependent();
            foreach (var e in col)
            {
                long id = Ids.Of(e.Id);
                if (_handled.Contains(id) || e.Category == null) continue;
                if (e.Category.CategoryType != CategoryType.Model) continue;
                var bic = (BuiltInCategory)(int)Ids.Of(e.Category.Id);
                if (SkipCats.Contains(bic)) continue;
                if (e is ElementType || e is Material || e is Sketch || e is SketchPlane) continue;
                var parts = GeometryIO.Extract(e, _doc);
                if (parts.Count == 0) continue;
                var full = Base(e, new ElementData());
                StoreGeometry(full, parts);
                _m.Others.Add(full);
            }
        }

        void ExportViews()
        {
            foreach (var v in new FilteredElementCollector(_doc).OfClass(typeof(View)).Cast<View>())
            {
                if (v.IsTemplate) continue;
                ViewData vd = null;
                try { vd = ViewIO.Export(v, _doc); } catch { }
                if (vd != null) { _m.Views.Add(vd); continue; }
                if (v is ViewSheet sh)
                {
                    var sd = new SheetData { Id = Ids.Of(sh.Id), Number = sh.SheetNumber, Name = sh.Name, Params = Params.Read(sh, _doc) };
                    var tb = new FilteredElementCollector(_doc, sh.Id).OfCategory(BuiltInCategory.OST_TitleBlocks).OfType<FamilyInstance>().FirstOrDefault();
                    if (tb != null) { sd.TitleBlockFamily = tb.Symbol.Family.Name; sd.TitleBlockType = tb.Symbol.Name; }
                    foreach (var vpId in sh.GetAllViewports())
                    {
                        if (_doc.GetElement(vpId) is Viewport vpt)
                            sd.Viewports.Add(new ViewportData { ViewId = Ids.Of(vpt.ViewId), Center = Geo.P(vpt.GetBoxCenter()) });
                    }
                    foreach (var ssi in new FilteredElementCollector(_doc, sh.Id).OfClass(typeof(ScheduleSheetInstance)).Cast<ScheduleSheetInstance>())
                        if (!ssi.IsTitleblockRevisionSchedule)
                            sd.Viewports.Add(new ViewportData { ViewId = Ids.Of(ssi.ScheduleId), Center = Geo.P(ssi.Point) });
                    _m.Sheets.Add(sd);
                }
                else if (v is ViewSchedule vs && !vs.IsTitleblockRevisionSchedule && !vs.IsInternalKeynoteSchedule)
                {
                    var sd = new ScheduleData { Id = Ids.Of(vs.Id), Name = vs.Name, CategoryId = (int)Ids.Of(vs.Definition.CategoryId) };
                    for (int i = 0; i < vs.Definition.GetFieldCount(); i++)
                    {
                        try { sd.Fields.Add(vs.Definition.GetField(i).GetName()); } catch { }
                    }
                    _m.Schedules.Add(sd);
                }
                else if (!(v is ViewSchedule)) Lose(v, "View type not rebuilt: " + v.ViewType, v);
            }
        }

        void ExportMaterials()
        {
            foreach (var m in new FilteredElementCollector(_doc).OfClass(typeof(Material)).Cast<Material>())
            {
                if (!_materials.Contains(Ids.Of(m.Id)) && !_materialNames.Contains(m.Name)) continue;
                var c = m.Color;
                _m.Materials.Add(new MaterialData
                {
                    Name = m.Name,
                    Color = c != null && c.IsValid ? new int[] { c.Red, c.Green, c.Blue } : null,
                    Transparency = m.Transparency,
                    Shininess = m.Shininess,
                    Smoothness = m.Smoothness,
                    MaterialClass = m.MaterialClass,
                    Params = Params.Read(m, _doc),
                });
            }
        }

        void ExportHostTypes()
        {
            foreach (var id in _hostTypes)
            {
                var t = _doc.GetElement(Ids.To(id)) as HostObjAttributes;
                if (t == null) continue;
                var d = new HostTypeData { Id = id, Name = t.Name, Params = Params.Read(t, _doc) };
                if (t is WallType wt) { d.Kind = "Wall"; d.WallKind = wt.Kind.ToString(); }
                else if (t is FloorType) d.Kind = "Floor";
                else if (t is CeilingType) d.Kind = "Ceiling";
                var cs = t.GetCompoundStructure();
                if (cs != null)
                {
                    foreach (var l in cs.GetLayers())
                    {
                        var mat = _doc.GetElement(l.MaterialId) as Material;
                        if (mat != null && !_m.Materials.Any(x => x.Name == mat.Name))
                            _m.Materials.Add(new MaterialData { Name = mat.Name, Color = mat.Color.IsValid ? new int[] { mat.Color.Red, mat.Color.Green, mat.Color.Blue } : null, Transparency = mat.Transparency, Shininess = mat.Shininess, Smoothness = mat.Smoothness, MaterialClass = mat.MaterialClass });
                        d.Layers.Add(new LayerData { Function = l.Function.ToString(), Width = l.Width, Material = mat?.Name });
                    }
                    d.ExteriorShellLayers = cs.GetNumberOfShellLayers(ShellLayerType.Exterior);
                    d.InteriorShellLayers = cs.GetNumberOfShellLayers(ShellLayerType.Interior);
                }
                _m.HostTypes.Add(d);
            }
        }

        // ---------------------------------------------------------------- lost items

        void Describe(Element e, out string family, out string type, out string level, out double[] center, out double[] size)
        {
            family = type = level = null; center = size = null;
            try
            {
                var t = _doc.GetElement(e.GetTypeId()) as ElementType;
                if (t != null) { type = t.Name; family = t.FamilyName; }
            }
            catch { }
            BoundingBoxXYZ bb = null;
            try { bb = e.get_BoundingBox(null); } catch { }
            if (bb == null && e.ViewSpecific && e.OwnerViewId != ElementId.InvalidElementId)
            {
                try { bb = e.get_BoundingBox(_doc.GetElement(e.OwnerViewId) as View); } catch { }
            }
            if (bb != null)
            {
                center = Geo.P((bb.Min + bb.Max) / 2);
                size = Geo.P(bb.Max - bb.Min);
            }
            // Sub-elements such as balusters can report a bounding box in local coordinates:
            // their insertion point is the reliable position.
            if (e.Location is LocationPoint lp)
            {
                try
                {
                    var p = lp.Point;
                    if (center == null || new XYZ(center[0], center[1], 0).DistanceTo(new XYZ(p.X, p.Y, 0)) > Math.Max(10, size != null ? Math.Max(size[0], size[1]) * 2 : 10))
                        center = Geo.P(new XYZ(p.X, p.Y, center != null ? center[2] : p.Z));
                }
                catch { }
            }
            level = LevelName(e, center != null ? center[2] : (double?)null);
        }

        List<Level> _levels;
        string LevelName(Element e, double? z)
        {
            try
            {
                if (e.LevelId != null && e.LevelId != ElementId.InvalidElementId) return _doc.GetElement(e.LevelId)?.Name;
                if (e is View v && v.GenLevel != null) return v.GenLevel.Name;
            }
            catch { }
            if (z == null) return null;
            _levels ??= new FilteredElementCollector(_doc).OfClass(typeof(Level)).Cast<Level>().OrderBy(l => l.Elevation).ToList();
            return _levels.LastOrDefault(l => l.Elevation <= z.Value + 1e-6)?.Name ?? _levels.FirstOrDefault()?.Name;
        }

        void Lose(Element e, string reason, View ownerView = null)
        {
            Describe(e, out var fam, out var type, out var level, out var center, out _);
            if (ownerView == null && e.ViewSpecific && e.OwnerViewId != ElementId.InvalidElementId)
                ownerView = _doc.GetElement(e.OwnerViewId) as View;
            _m.Lost.Add(new LostItem
            {
                Id = Ids.Of(e.Id), UniqueId = e.UniqueId,
                Category = e is View ? "Views" : e.Category?.Name ?? e.GetType().Name,
                Name = e.Name, Family = fam, Type = type,
                View = ownerView?.Name, LevelName = level, Center = center, Reason = reason,
            });
            _lostViews[Ids.Of(e.Id)] = ownerView != null ? Ids.Of(ownerView.Id) : -1;
        }

        // lost item id -> view to picture it in (-1 none)
        internal readonly Dictionary<long, long> _lostViews = new Dictionary<long, long>();

        static readonly HashSet<BuiltInCategory> RebuiltOnSheets = new HashSet<BuiltInCategory>
        {
            BuiltInCategory.OST_Viewports, BuiltInCategory.OST_ScheduleGraphics, BuiltInCategory.OST_TitleBlocks,
            BuiltInCategory.OST_Sun, BuiltInCategory.OST_SectionHeads, BuiltInCategory.OST_ElevationMarks,
            BuiltInCategory.OST_Cameras, BuiltInCategory.OST_Viewers,
        };

        void CountNotMigrated()
        {
            foreach (var e in new FilteredElementCollector(_doc).WhereElementIsNotElementType())
            {
                if (e.Category == null || !e.ViewSpecific || e is View) continue;
                if (RebuiltOnSheets.Contains((BuiltInCategory)(int)Ids.Of(e.Category.Id))) continue;
                var anno = AnnoIO.Export(e, _doc);
                if (anno != null) { _m.Annotations.Add(anno); continue; }
                Lose(e, "This kind of 2D element (dimension, spot elevation, keynote, revision cloud...) is not transferred yet");
            }
            foreach (var l in new FilteredElementCollector(_doc).OfCategory(BuiltInCategory.OST_RvtLinks).WhereElementIsNotElementType())
                Lose(l, "Revit link: downgrade the linked file separately and re-link it");
            foreach (var g in new FilteredElementCollector(_doc).OfCategory(BuiltInCategory.OST_IOSModelGroups).WhereElementIsNotElementType())
                Lose(g, "Model group: its members are kept, but ungrouped");
            foreach (var grp in _m.Lost.GroupBy(x => x.Category).OrderBy(x => x.Key))
                _m.NotMigrated.Add(new CountData { Category = grp.Key, Count = grp.Count(), Reason = grp.First().Reason });
        }
    }
}
