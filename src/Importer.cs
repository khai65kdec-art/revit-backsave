using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Architecture;
using Autodesk.Revit.DB.Structure;

namespace RevitBackVer
{
    /// <summary>
    /// Runs in the OLDER Revit, inside a new project created from the user's template.
    /// Rebuilds the model from a .rbk package. Native elements first; anything that cannot be
    /// rebuilt natively becomes a DirectShape with the original geometry, category and parameters.
    /// </summary>
    public partial class Importer
    {
        readonly Document _doc;
        readonly ZipArchive _zip;
        readonly PackageModel _m;
        readonly List<string> _familyLibs;
        public readonly ImportReport Report = new ImportReport();

        readonly Dictionary<long, ElementId> _map = new Dictionary<long, ElementId>();       // source id -> new id
        readonly Dictionary<long, ElementId> _typeMap = new Dictionary<long, ElementId>();   // source host type id -> new type id
        readonly Dictionary<string, ElementId> _mat = new Dictionary<string, ElementId>(StringComparer.OrdinalIgnoreCase);
        readonly List<Tuple<ElementId, ElementData, bool>> _paramJobs = new List<Tuple<ElementId, ElementData, bool>>();
        Dictionary<string, string> _rfaIndex;
        string _lastError;
        string _lastDetail;

        /// <summary>Called with the name of each section before it starts.</summary>
        public Action<string> Progress = _ => { };

        /// <summary>Family search time limit: library paths can point to a slow or very large network share.</summary>
        static readonly TimeSpan LibraryBudget = TimeSpan.FromSeconds(60);

        public Importer(Document doc, ZipArchive zip, params string[] familyLibraries)
        {
            _doc = doc;
            _zip = zip;
            _familyLibs = (familyLibraries ?? new string[0]).Where(x => !string.IsNullOrEmpty(x)).ToList();
            using (var s = zip.GetEntry("model.json").Open()) _m = Json.Read<PackageModel>(s);
        }

        public void Run()
        {
            Report.SourceFile = _m.SourceFile;
            Report.SourceRevitVersion = _m.SourceRevitVersion;
            Report.TargetRevitVersion = _doc.Application.VersionNumber;
            Report.ImportedAt = DateTime.Now.ToString("s");
            Report.NotMigrated = _m.NotMigrated;
            Report.Lost = _m.Lost ?? new List<LostItem>();
            Report.LevelImages = _m.LevelImages ?? new List<LevelImage>();

            using (var tg = new TransactionGroup(_doc, "BackVer: import"))
            {
                tg.Start();
                Step("Site and true north", ImportSite);
                Step("Materials", ImportMaterials);
                Step("Worksets", ImportWorksets);
                Step("Levels", ImportLevels);
                Step("Grids", ImportGrids);
                Step("Host types", ImportHostTypes);
                Step("Walls", ImportWalls);
                Step("Floors/ceilings", ImportSlabs);
                Step("Family instances", ImportInstances);
                Step("Rooms", ImportRooms);
                Step("Other elements", ImportOthers);
                Step("Parameters", ImportParameters);
                Step("Volume check", CheckVolumes);
                Step("Views", ImportViews);
                Step("Schedules", ImportSchedules);
                Step("Sheets", ImportSheets);
                Step("2D content (text, lines, regions, tags)", ImportAnnotations);
                tg.Assimilate();
            }
        }

        void Step(string name, Action a)
        {
            Progress(name);
            try { a(); Report.Log.Add("OK: " + name); }
            catch (Exception ex) { Report.Log.Add("ERROR in " + name + ": " + ex.Message); }
        }

        // ------------------------------------------------------------ transactions

        class FailureSwallower : IFailuresPreprocessor
        {
            public FailureProcessingResult PreprocessFailures(FailuresAccessor fa)
            {
                bool error = false;
                foreach (var f in fa.GetFailureMessages())
                {
                    if (f.GetSeverity() == FailureSeverity.Warning) fa.DeleteWarning(f);
                    else error = true;
                }
                return error ? FailureProcessingResult.ProceedWithRollBack : FailureProcessingResult.Continue;
            }
        }

        bool Tx(string name, Action body)
        {
            using (var t = new Transaction(_doc, name))
            {
                var o = t.GetFailureHandlingOptions();
                o.SetFailuresPreprocessor(new FailureSwallower());
                o.SetClearAfterRollback(true);
                t.SetFailureHandlingOptions(o);
                t.Start();
                try { body(); }
                catch (Exception ex)
                {
                    _lastDetail = ex.ToString().Replace("\r", "").Replace("\n", " / ");
                    if (_lastDetail.Length > 400) _lastDetail = _lastDetail.Substring(0, 400);
                    _lastError = ex.GetType().Name + (string.IsNullOrWhiteSpace(ex.Message) ? "" : ": " + ex.Message.Split('\n')[0].Trim())
                        + (ex is ArgumentException ae && ae.ParamName != null ? " [" + ae.ParamName + "]" : "");
                    if (t.GetStatus() == TransactionStatus.Started) t.RollBack();
                    return false;
                }
                var st = t.Commit();
                if (st != TransactionStatus.Committed) { _lastError = "Revit rejected the element (" + st + ")"; return false; }
                return true;
            }
        }

        /// <summary>Create one element in its own transaction. Returns the new id or null.</summary>
        ElementId Create(string name, Func<Element> create)
        {
            Element e = null;
            _lastError = null;
            bool ok = Tx(name, () => { e = create(); if (e == null) throw new Exception(_lastError ?? "not created"); });
            return ok && e != null && e.IsValidObject ? e.Id : null;
        }

        void Add(ElementData d, string status, ElementId newId, string note)
        {
            Report.Items.Add(new ReportItem
            {
                SourceId = d.Id, UniqueId = d.UniqueId, Category = d.Category, Name = d.Name,
                Status = status, NewId = newId != null ? Ids.Of(newId) : -1, Note = note,
                Family = d.Family, Type = d.Type, LevelName = d.LevelName, Center = d.Center, Image = d.Image,
            });
            switch (status)
            {
                case "native": Report.Native++; break;
                case "geometry": Report.Geometry++; break;
                case "skipped": Report.Skipped++; break;
                default: Report.Failed++; break;
            }
            if (newId != null)
            {
                _map[d.Id] = newId;
                _paramJobs.Add(Tuple.Create(newId, d, status == "geometry"));
            }
        }

        /// <summary>Native attempt, then DirectShape fallback, then report.</summary>
        ElementId NativeOrGeometry(ElementData d, bool nativeOk, Func<Element> native, string note)
        {
            if (nativeOk)
            {
                var id = Create("BackVer: " + d.Category, native);
                if (id != null) { Add(d, "native", id, note); return id; }
                note = (note != null ? note + "; " : "") + "native rebuild failed: " + _lastError;
            }
            var gid = d.HasGeometry ? CreateDirectShape(d) : null;
            if (gid != null) Add(d, "geometry", gid, note);
            else Add(d, "failed", null, (note != null ? note + "; " : "") + (d.HasGeometry ? _lastError : "no geometry"));
            return gid;
        }

        // ------------------------------------------------------------ lookups

        ElementId Mapped(long srcId) => _map.TryGetValue(srcId, out var id) ? id : null;

        Level LevelFor(long srcLevelId, double z)
        {
            var id = Mapped(srcLevelId);
            if (id != null && _doc.GetElement(id) is Level l) return l;
            var levels = new FilteredElementCollector(_doc).OfClass(typeof(Level)).Cast<Level>().OrderBy(x => x.Elevation).ToList();
            return levels.LastOrDefault(x => x.Elevation <= z + 1e-6) ?? levels.FirstOrDefault();
        }

        ElementId ResolveRef(ParamData d)
        {
            var id = Mapped(d.I);
            if (id != null) return id;
            if (d.RefName != null && _mat.TryGetValue(d.RefName, out var mid)) return mid;
            return null;
        }

        IEnumerable<T> OfClass<T>() where T : Element => new FilteredElementCollector(_doc).OfClass(typeof(T)).Cast<T>();

        // ------------------------------------------------------------ sections

        void ImportMaterials()
        {
            foreach (var m in OfClass<Material>()) _mat[m.Name] = m.Id;
            Tx("BackVer: materials", () =>
            {
                foreach (var md in _m.Materials)
                {
                    if (_mat.ContainsKey(md.Name)) continue;
                    var id = Material.Create(_doc, md.Name);
                    var mat = (Material)_doc.GetElement(id);
                    if (md.Color != null) mat.Color = new Color((byte)md.Color[0], (byte)md.Color[1], (byte)md.Color[2]);
                    mat.Transparency = md.Transparency;
                    mat.Shininess = md.Shininess;
                    mat.Smoothness = md.Smoothness;
                    if (!string.IsNullOrEmpty(md.MaterialClass)) mat.MaterialClass = md.MaterialClass;
                    foreach (var p in md.Params)
                        if (!p.ReadOnly && p.Storage != "ElementId" && !Params.Skip.Contains(p.BuiltIn)) Params.Apply(Params.Find(mat, p), p, null);
                    _mat[md.Name] = id;
                }
            });
        }

        void ImportWorksets()
        {
            if (!_doc.IsWorkshared) return;
            var names = _m.Walls.Cast<ElementData>().Concat(_m.Slabs).Concat(_m.Instances).Concat(_m.Others).Concat(_m.Levels).Concat(_m.Grids)
                .Select(x => x.Workset).Where(x => !string.IsNullOrEmpty(x)).Distinct().ToList();
            Tx("BackVer: worksets", () =>
            {
                foreach (var n in names)
                    if (WorksetTable.IsWorksetNameUnique(_doc, n)) Workset.Create(_doc, n);
            });
        }

        void ImportLevels()
        {
            var existing = OfClass<Level>().ToList();
            foreach (var ld in _m.Levels.OrderBy(x => x.Elevation))
            {
                var match = existing.FirstOrDefault(x => x.Name == ld.Name);
                if (match != null)
                {
                    Tx("BackVer: level", () => match.Elevation = ld.Elevation);
                    Add(ld, "native", match.Id, "matched template level by name");
                    continue;
                }
                var id = Create("BackVer: level", () =>
                {
                    var l = Level.Create(_doc, ld.Elevation);
                    try { l.Name = ld.Name; } catch { }
                    return l;
                });
                if (id != null) Add(ld, "native", id, null); else Add(ld, "failed", null, _lastError);
            }
            // Template levels that do not exist in the source model are left untouched on purpose:
            // deleting them would also delete their views.
        }

        void ImportGrids()
        {
            foreach (var gd in _m.Grids)
            {
                var id = Create("BackVer: grid", () =>
                {
                    var c = Geo.Curve(gd.Curve);
                    Grid g = c is Arc a ? Grid.Create(_doc, a) : Grid.Create(_doc, (Line)c);
                    try { g.Name = gd.Name; } catch { }
                    return g;
                });
                if (id != null) Add(gd, "native", id, null); else Add(gd, "failed", null, _lastError);
            }
        }

        void ImportHostTypes()
        {
            foreach (var t in _m.HostTypes)
            {
                ElementId newId = null;
                Tx("BackVer: type " + t.Name, () =>
                {
                    HostObjAttributes type = null;
                    if (t.Kind == "Wall")
                    {
                        type = OfClass<WallType>().FirstOrDefault(x => x.Name == t.Name && x.Kind == WallKind.Basic);
                        if (type == null) type = (HostObjAttributes)OfClass<WallType>().First(x => x.Kind == WallKind.Basic).Duplicate(t.Name);
                    }
                    else if (t.Kind == "Floor")
                    {
                        type = OfClass<FloorType>().FirstOrDefault(x => x.Name == t.Name);
                        if (type == null) type = (HostObjAttributes)OfClass<FloorType>().First(x => !x.IsFoundationSlab && x.GetCompoundStructure() != null).Duplicate(t.Name);
                    }
                    else if (t.Kind == "Ceiling")
                    {
                        type = OfClass<CeilingType>().FirstOrDefault(x => x.Name == t.Name);
                        if (type == null)
                        {
                            var baseType = OfClass<CeilingType>().FirstOrDefault(x => (x.GetCompoundStructure() != null) == (t.Layers.Count > 0)) ?? OfClass<CeilingType>().First();
                            type = (HostObjAttributes)baseType.Duplicate(t.Name);
                        }
                    }
                    if (type == null) return;
                    if (t.Layers.Count > 0 && type.GetCompoundStructure() != null)
                    {
                        var layers = t.Layers.Select(l => new CompoundStructureLayer(
                            l.Width,
                            Enum.TryParse(l.Function, out MaterialFunctionAssignment f) ? f : MaterialFunctionAssignment.Structure,
                            l.Material != null && _mat.TryGetValue(l.Material, out var mid) ? mid : ElementId.InvalidElementId)).ToList();
                        try
                        {
                            var cs = type.GetCompoundStructure();
                            cs.SetLayers(layers);
                            cs.SetNumberOfShellLayers(ShellLayerType.Exterior, Math.Min(t.ExteriorShellLayers, layers.Count));
                            cs.SetNumberOfShellLayers(ShellLayerType.Interior, Math.Min(t.InteriorShellLayers, layers.Count - Math.Min(t.ExteriorShellLayers, layers.Count)));
                            type.SetCompoundStructure(cs);
                        }
                        catch (Exception ex) { Report.Log.Add("Type '" + t.Name + "': layers not reproduced (" + ex.Message + ")"); }
                    }
                    foreach (var p in t.Params)
                        if (!p.ReadOnly && !Params.Skip.Contains(p.BuiltIn)) Params.Apply(Params.Find(type, p), p, ResolveRef);
                    newId = type.Id;
                });
                if (newId != null) _typeMap[t.Id] = newId;
                else Report.Log.Add("Type '" + t.Name + "' could not be created: " + _lastError);
            }
        }

        void ImportWalls()
        {
            foreach (var w in _m.Walls)
            {
                if (!w.NativeOk && !w.HasGeometry && w.Note != null && w.Note.StartsWith("Curtain wall"))
                {
                    Add(w, "skipped", null, "curtain wall: kept through its panels and mullions (geometry)");
                    continue;
                }
                _typeMap.TryGetValue(w.TypeId, out var typeId);
                var id = NativeOrGeometry(w, w.NativeOk && typeId != null, () => BestWall(w, typeId), w.Note);
                if (w.Openings == null || !(id != null && _doc.GetElement(id) is Wall host)) continue;
                foreach (var o in w.Openings)
                    if (!Cut(host, o))
                        Report.Log.Add("Wall " + w.Id + ": opening not rebuilt (" + _lastError + ")");
            }
        }

        /// <summary>
        /// Revit can accept a profile and still put the wall at another height or stretch it. So each way of building
        /// the wall is tried and measured against the source, and the closest one is kept.
        /// </summary>
        Element BestWall(WallData w, ElementId typeId)
        {
            var ways = new List<(string Name, Func<Wall> Build)>();
            if (w.Sketch != null) ways.Add(("sketch", () => WallFromProfile(w, w.Sketch, typeId)));
            if (w.Profile != null) ways.Add(("outline", () => WallFromProfile(w, w.Profile, typeId)));
            ways.Add(("plain", () => PlainWall(w, typeId)));

            int best = -1;
            double bestError = double.MaxValue;
            string failure = null;
            for (int i = 0; i < ways.Count; i++)
                using (var st = new SubTransaction(_doc))
                {
                    st.Start();
                    try
                    {
                        var wall = ways[i].Build();
                        _doc.Regenerate();
                        double error = WallError(w, wall);
                        if (error < bestError) { best = i; bestError = error; }
                        if (error < 0.005) { st.Commit(); return Built(w, wall, ways[i].Name); }
                    }
                    catch (Exception ex) { failure = ways[i].Name + ": " + ex.Message.Split('\n')[0].Trim(); }
                    if (st.GetStatus() == TransactionStatus.Started) st.RollBack();
                }
            if (best < 0) throw new Exception(failure);
            if (failure != null) Report.Log.Add("Wall " + w.Id + ": " + failure);
            // Walls built later still change the ends of this one, which matters for a short wall.
            double joins = w.GrossVolume > 1e-6 && w.Size != null ? _doc.GetElement(typeId) is WallType wt ? wt.Width * wt.Width * w.Size[2] / w.GrossVolume : 0 : 0;
            if (w.HasGeometry && bestError > 0.1 + joins)
                throw new Exception($"no native wall came closer than {bestError * 100:0} % to the original, so its exact shape was kept");
            if (ways.Count > 1) Report.Log.Add($"Wall {w.Id}: no exact rebuild, kept '{ways[best].Name}' (off by {bestError * 100:0.#} %)");
            return Built(w, ways[best].Build(), ways[best].Name);
        }

        static Wall Built(WallData w, Wall wall, string way)
        {
            // An outline already fixes position and height; writing these afterwards would move or stretch the wall.
            if (way != "plain") w.Params.RemoveAll(p => ProfileDriven.Contains(p.BuiltIn));
            return wall;
        }

        /// <summary>Relative difference from the source in volume, bottom and top; 0 is exact.</summary>
        static double WallError(WallData w, Wall wall)
        {
            double error = w.GrossVolume > 1e-6 ? Math.Abs(Geo.Volume(wall) - w.GrossVolume) / w.GrossVolume : 0;
            var bb = wall.get_BoundingBox(null);
            if (bb == null) return double.MaxValue;
            if (w.Center != null && w.Size != null && w.Size[2] > 1e-6)
                error += (Math.Abs(bb.Min.Z - (w.Center[2] - w.Size[2] / 2)) + Math.Abs(bb.Max.Z - (w.Center[2] + w.Size[2] / 2))) / w.Size[2];
            return error;
        }

        Wall WallFromProfile(WallData w, List<CurveData> profile, ElementId typeId)
        {
            var edges = profile.Select(Geo.Curve).ToList();
            double bottom = edges.Min(c => Math.Min(c.GetEndPoint(0).Z, c.GetEndPoint(1).Z));
            // Created as non-structural: Revit builds a structural profile wall downwards from the level, 20 ft deep.
            var wall = Wall.Create(_doc, edges, typeId, LevelFor(w.LevelId, bottom).Id, false);
            wall.get_Parameter(BuiltInParameter.WALL_KEY_REF_PARAM)?.Set(w.LocationLine);
            _doc.Regenerate();
            if (w.Facing != null && wall.Orientation.DotProduct(Geo.X(w.Facing)) < 0) { wall.Flip(); _doc.Regenerate(); }
            // Changing the location line or flipping can shift the wall sideways: put it back on the source line.
            var gap = Geo.Curve(w.Curve).GetEndPoint(0) - ((LocationCurve)wall.Location).Curve.GetEndPoint(0);
            var side = wall.Orientation * gap.DotProduct(wall.Orientation);
            if (side.GetLength() > 1e-6) ElementTransformUtils.MoveElement(_doc, wall.Id, side);
            // Revit puts the lowest point of the profile on the level, whatever its height: lift it with the base offset.
            _doc.Regenerate();
            var offset = wall.get_Parameter(BuiltInParameter.WALL_BASE_OFFSET);
            double lift = bottom - wall.get_BoundingBox(null).Min.Z;
            if (Math.Abs(lift) > 1e-6) offset.Set(offset.AsDouble() + lift);
            if (w.Structural) wall.get_Parameter(BuiltInParameter.WALL_STRUCTURAL_SIGNIFICANT)?.Set(1);
            return wall;
        }

        Wall PlainWall(WallData w, ElementId typeId)
        {
            var curve = Geo.Curve(w.Curve);
            var level = LevelFor(w.LevelId, curve.GetEndPoint(0).Z);
            var wall = Wall.Create(_doc, curve, typeId, level.Id, w.Height > 0.01 ? w.Height : 10, w.BaseOffset, w.Flipped, w.Structural);
            wall.get_Parameter(BuiltInParameter.WALL_KEY_REF_PARAM)?.Set(w.LocationLine);
            ((LocationCurve)wall.Location).Curve = curve;
            var top = Mapped(w.TopLevelId);
            if (top != null)
            {
                wall.get_Parameter(BuiltInParameter.WALL_HEIGHT_TYPE)?.Set(top);
                wall.get_Parameter(BuiltInParameter.WALL_TOP_OFFSET)?.Set(w.TopOffset);
            }
            return wall;
        }

        static readonly HashSet<int> ProfileDriven = new HashSet<int>(new[]
        {
            BuiltInParameter.WALL_BASE_CONSTRAINT, BuiltInParameter.WALL_BASE_OFFSET, BuiltInParameter.WALL_HEIGHT_TYPE,
            BuiltInParameter.WALL_TOP_OFFSET, BuiltInParameter.WALL_USER_HEIGHT_PARAM,
        }.Select(b => (int)b));

        /// <summary>An element can be created without error and still differ (attached top, missing cut): say so in the report.</summary>
        void CheckVolumes()
        {
            Tx("BackVer: regenerate", () => _doc.Regenerate());
            var items = Report.Items.Where(i => i.Status == "native").GroupBy(i => i.SourceId).ToDictionary(g => g.Key, g => g.First());
            foreach (var d in _m.Walls.Cast<ElementData>().Concat(_m.Slabs).Concat(_m.Instances))
            {
                if (d.Volume <= 1e-6 || !items.TryGetValue(d.Id, out var item)) continue;
                var e = _doc.GetElement(Ids.To(item.NewId));
                if (e == null) continue;
                double now = Geo.Volume(e);
                var bb = e.get_BoundingBox(null);
                if (bb != null && d.Center != null && d.Size != null)
                {
                    // Joins change the ends of a wall, so walls and slabs are checked by height only.
                    double shift = d is InstanceData
                        ? ((bb.Min + bb.Max) / 2).DistanceTo(Geo.X(d.Center))
                        : Math.Max(Math.Abs(bb.Min.Z - d.Center[2] + d.Size[2] / 2), Math.Abs(bb.Max.Z - d.Center[2] - d.Size[2] / 2));
                    if (shift > 0.05)
                    {
                        item.Note = (item.Note != null ? item.Note + "; " : "") + $"position or height differs from the original by {shift * 304.8:0} mm";
                        Report.Log.Add($"{d.Category} {d.Id}: position or height differs by {shift * 304.8:0} mm");
                    }
                }
                if (Math.Abs(now - d.Volume) <= d.Volume * 0.01) continue;
                item.Note = (item.Note != null ? item.Note + "; " : "") + "volume differs from the original by more than 1 % (cut, profile, join or family version not fully matched)";
                Report.Log.Add($"{d.Category} {d.Id}: volume {d.Volume * 0.0283168466:0.####} -> {now * 0.0283168466:0.####} m3");
            }
        }

        void ImportSlabs()
        {
            foreach (var s in _m.Slabs)
            {
                _typeMap.TryGetValue(s.TypeId, out var typeId);
                NativeOrGeometry(s, s.NativeOk && typeId != null, () =>
                {
                    var loops = s.Loops.Select(l => CurveLoop.Create(l.Select(Geo.Curve).ToList())).ToList();
                    var level = LevelFor(s.LevelId, 0);
                    Element e = s.Kind == "Ceiling"
                        ? (Element)Ceiling.Create(_doc, loops, typeId, level.Id)
                        : Floor.Create(_doc, loops, typeId, level.Id);
                    return e;
                }, s.Note);
            }
        }

        // ---- families

        readonly Dictionary<string, FamilySymbol> _symbols = new Dictionary<string, FamilySymbol>();

        FamilySymbol FindSymbol(InstanceData d)
        {
            string key = d.FamilyName + "\u0001" + d.TypeName;
            if (_symbols.TryGetValue(key, out var cached) && cached.IsValidObject) return cached;
            var family = OfClass<Family>().FirstOrDefault(f => f.Name == d.FamilyName);
            if (family == null && LoadFromLibrary(d.FamilyName))
                family = OfClass<Family>().FirstOrDefault(f => f.Name == d.FamilyName);
            if (family == null) return null;
            var syms = family.GetFamilySymbolIds().Select(id => _doc.GetElement(id)).OfType<FamilySymbol>().ToList();
            var sym = syms.FirstOrDefault(x => x.Name == d.TypeName);
            if (sym == null && syms.Count > 0)
            {
                Tx("BackVer: family type", () =>
                {
                    sym = (FamilySymbol)syms[0].Duplicate(d.TypeName);
                    foreach (var p in d.TypeParams)
                        if (!p.ReadOnly && !Params.Skip.Contains(p.BuiltIn)) Params.Apply(Params.Find(sym, p), p, ResolveRef);
                });
            }
            if (sym != null && !sym.IsActive) Tx("BackVer: activate", () => sym.Activate());
            if (sym != null) _symbols[key] = sym;
            return sym;
        }

        bool LoadFromLibrary(string familyName)
        {
            if (_familyLibs.Count == 0) return false;
            if (_rfaIndex == null)
            {
                _rfaIndex = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                var clock = System.Diagnostics.Stopwatch.StartNew();
                foreach (var lib in _familyLibs) IndexFamilies(lib, clock);
                if (clock.Elapsed > LibraryBudget) Report.Log.Add("Family search stopped after " + LibraryBudget.TotalSeconds + " s; some library folders were not searched.");
                Report.Log.Add("Family library: " + _rfaIndex.Count + " families in " + string.Join("; ", _familyLibs));
            }
            if (!_rfaIndex.TryGetValue(familyName, out var path)) return false;
            bool loaded = false;
            Tx("BackVer: load family", () => { loaded = _doc.LoadFamily(path, out Family _); });
            if (loaded) Report.Log.Add("Loaded family from library: " + path);
            return loaded;
        }

        /// <summary>First folder wins for a family name. A folder that cannot be read is skipped, not fatal.</summary>
        void IndexFamilies(string dir, System.Diagnostics.Stopwatch clock)
        {
            if (clock.Elapsed > LibraryBudget) return;
            try
            {
                foreach (var f in Directory.EnumerateFiles(dir, "*.rfa"))
                {
                    var n = Path.GetFileNameWithoutExtension(f);
                    if (!_rfaIndex.ContainsKey(n)) _rfaIndex[n] = f;
                }
                foreach (var sub in Directory.EnumerateDirectories(dir)) IndexFamilies(sub, clock);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        void ImportInstances()
        {
            // Parents first, so that nested shared components created by a parent are not duplicated.
            var ordered = _m.Instances.Where(i => i.SuperComponentId < 0).Concat(_m.Instances.Where(i => i.SuperComponentId >= 0));
            var bySrc = _m.Instances.ToDictionary(i => i.Id);
            foreach (var d in ordered)
            {
                if (d.SuperComponentId >= 0 && Mapped(d.SuperComponentId) != null &&
                    Report.Items.Any(r => r.SourceId == d.SuperComponentId && r.Status == "native"))
                {
                    Add(d, "skipped", null, "created automatically by its parent family");
                    continue;
                }
                FamilySymbol sym = d.NativeOk ? FindSymbol(d) : null;
                string note = d.NativeOk && sym == null ? "family '" + d.FamilyName + "' not available in this Revit version (add it to the family library folder)" : null;
                if (d.InPlace) note = "in-place family rebuilt as geometry";
                if (d.Mirrored && d.HostId < 0) note = (note != null ? note + "; " : "") + "mirrored instance";

                var id = NativeOrGeometry(d, sym != null, () => PlaceInstance(d, sym), note);
                if (id != null && _doc.GetElement(id) is DirectShape && d.HostId >= 0 &&
                    (d.CategoryId == (int)BuiltInCategory.OST_Doors || d.CategoryId == (int)BuiltInCategory.OST_Windows))
                    CutOpening(d, id);
            }
        }

        Element PlaceInstance(InstanceData d, FamilySymbol sym)
        {
            Enum.TryParse(d.StructuralType, out StructuralType st);
            if (d.Curve != null)
            {
                if (st == StructuralType.NonStructural) throw new Exception("line-based non-structural family");
                var c = Geo.Curve(d.Curve);
                return _doc.Create.NewFamilyInstance(c, sym, LevelFor(d.LevelId, Math.Min(c.GetEndPoint(0).Z, c.GetEndPoint(1).Z)), st);
            }
            var pt = Geo.X(d.Point);
            var level = LevelFor(d.LevelId, pt.Z);
            var hostId = Mapped(d.HostId);
            var host = hostId != null ? _doc.GetElement(hostId) : null;
            FamilyInstance fi;
            if (host != null && !(host is DirectShape))
                fi = _doc.Create.NewFamilyInstance(pt, sym, host, level, st);
            else if (d.HostId >= 0 && (d.CategoryId == (int)BuiltInCategory.OST_Doors || d.CategoryId == (int)BuiltInCategory.OST_Windows))
                throw new Exception("host wall was not rebuilt natively");
            else
                fi = _doc.Create.NewFamilyInstance(pt, sym, level, st);
            _doc.Regenerate();

            if (host == null && fi.Location is LocationPoint lp)
            {
                double delta = d.Rotation - lp.Rotation;
                if (Math.Abs(delta) > 1e-7)
                    ElementTransformUtils.RotateElement(_doc, fi.Id, Line.CreateBound(lp.Point, lp.Point + XYZ.BasisZ), delta);
            }
            if (fi.CanFlipFacing && fi.FacingFlipped != d.FacingFlipped) fi.flipFacing();
            if (fi.CanFlipHand && fi.HandFlipped != d.HandFlipped) fi.flipHand();
            return fi;
        }

        /// <summary>
        /// Cuts a rectangle in a wall and checks that the wall got smaller. A hole that starts at the foot of the wall
        /// (a door) is retried with its lower edge just below and just above the foot.
        /// </summary>
        bool Cut(Wall wall, double[] r)
        {
            foreach (var dz in new[] { 0, -0.1, 0.005 })
            {
                bool done = Tx("BackVer: opening", () =>
                {
                    double before = Geo.Volume(wall);
                    _doc.Create.NewOpening(wall, new XYZ(r[0], r[1], r[2] + dz), new XYZ(r[3], r[4], r[5]));
                    _doc.Regenerate();
                    if (Geo.Volume(wall) >= before - 1e-6) throw new Exception("the opening did not cut the wall");
                });
                if (done) return true;
            }
            return false;
        }

        void CutOpening(InstanceData d, ElementId directShapeId)
        {
            var wall = _doc.GetElement(Mapped(d.HostId) ?? ElementId.InvalidElementId) as Wall;
            if (wall != null && d.Hole != null)
            {
                if (!Cut(wall, d.Hole)) Report.Log.Add("Wall " + d.HostId + ": hole for " + d.Category + " " + d.Id + " not cut (" + _lastError + ")");
                return;
            }
            var bb = _doc.GetElement(directShapeId)?.get_BoundingBox(null);
            if (wall == null || bb == null || !((wall.Location as LocationCurve)?.Curve is Line line)) return;
            var dir = line.Direction;
            var start = line.GetEndPoint(0);
            double tMin = double.MaxValue, tMax = double.MinValue;
            foreach (var x in new[] { bb.Min.X, bb.Max.X })
                foreach (var y in new[] { bb.Min.Y, bb.Max.Y })
                {
                    double t = (new XYZ(x, y, start.Z) - start).DotProduct(dir);
                    tMin = Math.Min(tMin, t); tMax = Math.Max(tMax, t);
                }
            var p1 = start + dir * tMin; var p2 = start + dir * tMax;
            if (!Cut(wall, new[] { p1.X, p1.Y, bb.Min.Z, p2.X, p2.Y, bb.Max.Z }))
                Report.Log.Add("Wall " + d.HostId + ": hole for " + d.Category + " " + d.Id + " not cut (" + _lastError + ")");
        }

        void ImportRooms()
        {
            foreach (var r in _m.Rooms)
            {
                var id = Create("BackVer: room", () =>
                {
                    var level = LevelFor(r.LevelId, r.Point[2]);
                    var room = _doc.Create.NewRoom(level, new UV(r.Point[0], r.Point[1]));
                    if (!string.IsNullOrEmpty(r.Number)) room.Number = r.Number;
                    if (!string.IsNullOrEmpty(r.RoomName)) room.Name = r.RoomName;
                    return room;
                });
                if (id != null) Add(r, "native", id, null); else Add(r, "failed", null, _lastError);
            }
        }

        void ImportOthers()
        {
            foreach (var d in _m.Others) NativeOrGeometry(d, false, null, null);
        }

        // ---- DirectShape fallback

        ElementId CreateDirectShape(ElementData d)
        {
            var entry = _zip.GetEntry("geom/" + d.Id + ".bin");
            if (entry == null) { _lastError = "no geometry in package"; return null; }
            List<MeshPart> parts;
            using (var s = entry.Open()) parts = GeometryIO.Read(s);
            double tol = _doc.Application.ShortCurveTolerance;

            return Create("BackVer: geometry", () =>
            {
                var b = new TessellatedShapeBuilder { Target = TessellatedShapeBuilderTarget.AnyGeometry, Fallback = TessellatedShapeBuilderFallback.Mesh };
                b.OpenConnectedFaceSet(false);
                int faces = 0;
                foreach (var p in parts)
                {
                    var matId = _mat.TryGetValue(p.Material ?? "", out var mid) ? mid : ElementId.InvalidElementId;
                    for (int i = 0; i + 2 < p.Triangles.Count; i += 3)
                    {
                        XYZ a = p.Vertices[p.Triangles[i]], c1 = p.Vertices[p.Triangles[i + 1]], c2 = p.Vertices[p.Triangles[i + 2]];
                        if (a.DistanceTo(c1) < tol || c1.DistanceTo(c2) < tol || c2.DistanceTo(a) < tol) continue;
                        if ((c1 - a).CrossProduct(c2 - a).GetLength() < 1e-9) continue;
                        b.AddFace(new TessellatedFace(new List<XYZ> { a, c1, c2 }, matId));
                        faces++;
                    }
                }
                b.CloseConnectedFaceSet();
                if (faces == 0) throw new Exception("geometry too small for Revit");
                b.Build();
                var result = b.GetBuildResult();
                var catId = Ids.To(d.CategoryId);
                if (!DirectShape.IsValidCategoryId(catId, _doc)) catId = new ElementId(BuiltInCategory.OST_GenericModel);
                var ds = DirectShape.CreateElement(_doc, catId);
                ds.ApplicationId = "RevitBackVer";
                ds.ApplicationDataId = d.UniqueId;
                ds.SetShape(result.GetGeometricalObjects());
                try { ds.SetName(d.Name); } catch { }
                return ds;
            });
        }

        // ---- parameters

        void ImportParameters()
        {
            // 1) Find user parameters (project/shared) that the new elements do not have yet, and bind them.
            var needed = new Dictionary<string, Tuple<ParamData, CategorySet>>();
            foreach (var job in _paramJobs)
            {
                var e = _doc.GetElement(job.Item1);
                if (e?.Category == null || !e.Category.AllowsBoundParameters) continue;
                foreach (var p in job.Item2.Params)
                {
                    if (Params.Skip.Contains(p.BuiltIn) || Params.Find(e, p) != null) continue;
                    if (p.BuiltIn != 0 && (!job.Item3 || p.ReadOnly)) continue; // built-ins: keep only on geometry fallbacks
                    string name = p.BuiltIn != 0 ? "BS_" + p.Name : p.Name;
                    if (e.LookupParameter(name) != null) continue;
                    if (!needed.TryGetValue(name, out var n)) { n = Tuple.Create(p, _doc.Application.Create.NewCategorySet()); needed[name] = n; }
                    if (!n.Item2.Contains(e.Category)) n.Item2.Insert(e.Category);
                }
            }
            if (needed.Count > 0) BindParameters(needed);

            // 2) Write values.
            Tx("BackVer: parameter values", () =>
            {
                foreach (var job in _paramJobs)
                {
                    var e = _doc.GetElement(job.Item1);
                    if (e == null) continue;
                    foreach (var p in job.Item2.Params)
                    {
                        if (Params.Skip.Contains(p.BuiltIn)) continue;
                        var par = Params.Find(e, p);
                        if (par == null && (p.BuiltIn == 0 || job.Item3)) par = e.LookupParameter(p.BuiltIn != 0 ? "BS_" + p.Name : p.Name);
                        if (par == null) continue;
                        if (par.IsReadOnly) continue;
                        bool ok;
                        if (par.StorageType == StorageType.String && p.Storage != "String")
                            ok = par.Set(p.RefName ?? p.Display ?? (p.Storage == "Double" ? p.D.ToString() : p.I.ToString()));
                        else ok = Params.Apply(par, p, ResolveRef);
                        if (ok) Report.ParamsSet++; else Report.ParamsFailed++;
                    }
                    if (_doc.IsWorkshared && !string.IsNullOrEmpty(job.Item2.Workset))
                    {
                        var ws = new FilteredWorksetCollector(_doc).OfKind(WorksetKind.UserWorkset).FirstOrDefault(w => w.Name == job.Item2.Workset);
                        var wp = e.get_Parameter(BuiltInParameter.ELEM_PARTITION_PARAM);
                        if (ws != null && wp != null && !wp.IsReadOnly) wp.Set(ws.Id.IntegerValue);
                    }
                }
                foreach (var p in _m.ProjectInfo)
                    if (!p.ReadOnly && !Params.Skip.Contains(p.BuiltIn)) Params.Apply(Params.Find(_doc.ProjectInformation, p), p, ResolveRef);
            });
        }

        void BindParameters(Dictionary<string, Tuple<ParamData, CategorySet>> needed)
        {
            var app = _doc.Application;
            string original = app.SharedParametersFilename;
            string temp = Path.Combine(Path.GetTempPath(), "RevitBackVer_" + Guid.NewGuid().ToString("N") + ".txt");
            File.WriteAllText(temp, "");
            try
            {
                app.SharedParametersFilename = temp;
                var file = app.OpenSharedParameterFile();
                var group = file.Groups.Create("RevitBackVer");
                Tx("BackVer: bind parameters", () =>
                {
                    foreach (var kv in needed)
                    {
                        var p = kv.Value.Item1;
                        ForgeTypeId spec = SpecTypeId.String.Text;
                        bool keepType = p.BuiltIn == 0 && p.Storage != "ElementId" && !string.IsNullOrEmpty(p.DataType);
                        if (keepType)
                        {
                            try { var f = new ForgeTypeId(p.DataType); if (SpecUtils.IsSpec(f)) spec = f; else keepType = false; }
                            catch { keepType = false; }
                        }
                        var opt = new ExternalDefinitionCreationOptions(kv.Key, spec);
                        if (keepType && p.Guid != null) opt.GUID = new Guid(p.Guid);
                        Definition def;
                        try { def = group.Definitions.Create(opt); }
                        catch { def = group.Definitions.Create(new ExternalDefinitionCreationOptions(kv.Key, SpecTypeId.String.Text)); }
                        var binding = app.Create.NewInstanceBinding(kv.Value.Item2);
                        if (!_doc.ParameterBindings.Insert(def, binding))
                            _doc.ParameterBindings.ReInsert(def, binding);
                    }
                });
            }
            finally
            {
                try { app.SharedParametersFilename = original; } catch { }
                try { File.Delete(temp); } catch { }
            }
        }

        // ---- views, schedules, sheets

        void ImportSchedules()
        {
            foreach (var s in _m.Schedules)
            {
                ElementId id = null;
                Tx("BackVer: schedule", () =>
                {
                    var vs = ViewSchedule.CreateSchedule(_doc, Ids.To(s.CategoryId));
                    try { vs.Name = CleanName(s.Name); } catch { }
                    var def = vs.Definition;
                    var fields = def.GetSchedulableFields();
                    foreach (var name in s.Fields)
                    {
                        var sf = fields.FirstOrDefault(f => f.GetName(_doc) == name) ?? fields.FirstOrDefault(f => f.GetName(_doc) == "BS_" + name);
                        if (sf != null) def.AddField(sf);
                        else Report.Log.Add("Schedule '" + s.Name + "': field '" + name + "' not available");
                    }
                    id = vs.Id;
                });
                if (id != null) _map[s.Id] = id; else Report.Log.Add("Schedule '" + s.Name + "' not created: " + _lastError);
            }
        }

        void ImportSheets()
        {
            var titleBlocks = new FilteredElementCollector(_doc).OfCategory(BuiltInCategory.OST_TitleBlocks).WhereElementIsElementType().OfType<FamilySymbol>().ToList();
            foreach (var s in _m.Sheets)
            {
                ViewSheet sheetRef = null;
                Tx("BackVer: sheet", () =>
                {
                    var tb = titleBlocks.FirstOrDefault(x => x.Family.Name == s.TitleBlockFamily && x.Name == s.TitleBlockType) ?? titleBlocks.FirstOrDefault();
                    if (tb != null && !tb.IsActive) tb.Activate();
                    var sheet = OfClass<ViewSheet>().FirstOrDefault(x => x.SheetNumber == s.Number);
                    if (sheet == null)
                    {
                        sheet = ViewSheet.Create(_doc, tb?.Id ?? ElementId.InvalidElementId);
                        try { sheet.SheetNumber = s.Number; } catch { Report.Log.Add("Sheet number '" + s.Number + "' could not be set"); }
                    }
                    sheetRef = sheet;
                    sheet.Name = s.Name;
                    foreach (var p in s.Params)
                        if (!p.ReadOnly && !Params.Skip.Contains(p.BuiltIn) && p.BuiltIn != (int)BuiltInParameter.SHEET_NUMBER && p.BuiltIn != (int)BuiltInParameter.SHEET_NAME)
                            Params.Apply(Params.Find(sheet, p), p, ResolveRef);
                    foreach (var vp in s.Viewports)
                    {
                        var vid = Mapped(vp.ViewId);
                        if (vid == null) continue;
                        if (_doc.GetElement(vid) is ViewSchedule) ScheduleSheetInstance.Create(_doc, sheet.Id, vid, Geo.X(vp.Center));
                        else if (Viewport.CanAddViewToSheet(_doc, sheet.Id, vid)) Viewport.Create(_doc, sheet.Id, vid, Geo.X(vp.Center));
                    }
                });
                if (sheetRef != null && sheetRef.IsValidObject) _map[s.Id] = sheetRef.Id;
            }
        }
    }
}
