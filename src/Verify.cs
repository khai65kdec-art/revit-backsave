using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using Autodesk.Revit.ApplicationServices;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Architecture;
using Autodesk.Revit.DB.Events;

namespace RevitBackVer
{
    /// <summary>
    /// Compares the original model with a downgraded copy, whichever tool made the copy, and lists what is
    /// missing, became a plain shape, or changed. Runs in the newer Revit: the copy is opened in the
    /// background (Revit upgrades it in memory) and closed without saving. Neither file is changed.
    /// </summary>
    public class Verifier
    {
        const double LengthTol = 0.01;   // feet, about 3 mm
        const double VolumeTol = 0.005;  // 0.5 %
        const int MaxValueRows = 100000;

        readonly Document _a, _b;
        readonly VerifyReport _r = new VerifyReport();
        readonly Dictionary<long, long> _views2D = new Dictionary<long, long>();
        public Action<string> Log = _ => { };
        public int MaxImages = 200;
        public Dictionary<string, byte[]> Images { get; } = new Dictionary<string, byte[]>();

        Verifier(Document original, Document copy) { _a = original; _b = copy; }

        /// <summary>Opens the copy, compares, writes &lt;copy&gt;_verify.pdf/.xlsx/.json. Returns the report and the PDF path.</summary>
        public static (VerifyReport Report, string Path) Run(Document original, string copyPath, string outputBase = null, int maxImages = 200, Action<string> log = null)
        {
            var app = original.Application;
            if (SamePath(original.PathName, copyPath)) throw new InvalidOperationException("Choose the downgraded copy, not the open model itself.");
            string format = BasicFileInfo.Extract(copyPath).Format;
            var open = app.Documents.Cast<Document>().FirstOrDefault(d => SamePath(d.PathName, copyPath));
            var copy = open ?? Open(app, copyPath);
            try
            {
                var v = new Verifier(original, copy) { MaxImages = maxImages, Log = log ?? (_ => { }) };
                v._r.OriginalFile = string.IsNullOrEmpty(original.PathName) ? original.Title : Path.GetFileName(original.PathName);
                v._r.OriginalVersion = app.VersionNumber;
                v._r.CopyFile = Path.GetFileName(copyPath);
                v._r.CopyVersion = format;
                v._r.VerifiedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm");
                v.Compare();
                v.TakePictures();
                string path = VerifyFiles.Save(outputBase ?? copyPath, v._r, v.Images);
                return (v._r, path);
            }
            finally { if (open == null) copy.Close(false); }
        }

        static bool SamePath(string a, string b) =>
            !string.IsNullOrEmpty(a) && !string.IsNullOrEmpty(b) && string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

        static Document Open(Application app, string path)
        {
            var opt = new OpenOptions();
            if (BasicFileInfo.Extract(path).IsWorkshared) opt.DetachFromCentralOption = DetachFromCentralOption.DetachAndPreserveWorksets;
            EventHandler<FailuresProcessingEventArgs> quiet = (s, e) =>
            {
                var fa = e.GetFailuresAccessor();
                foreach (var f in fa.GetFailureMessages())
                    if (f.GetSeverity() == FailureSeverity.Warning) fa.DeleteWarning(f);
            };
            app.FailuresProcessing += quiet;
            try { return app.OpenDocumentFile(ModelPathUtils.ConvertUserVisiblePathToModelPath(path), opt); }
            finally { app.FailuresProcessing -= quiet; }
        }

        // ------------------------------------------------------------ reading

        enum Kind { Model, View, Annotation, Internal }

        class Item
        {
            public Element E;
            public Kind Kind;
            public string Class, Category, Family = "", Type = "", Name = "", ViewName;
            public long CategoryId;
            public XYZ Min, Max;
            public XYZ Center => Min == null ? null : (Min + Max) * 0.5;
            public Item Match;
            public bool Taken, NewId;
        }

        List<Item> Read(Document doc)
        {
            var list = new List<Item>();
            foreach (var e in new FilteredElementCollector(doc).WhereElementIsNotElementType())
            {
                var c = e.Category;
                if (c == null) continue;
                var i = new Item { E = e, Class = e.GetType().Name, Category = c.Name, CategoryId = Ids.Of(c.Id), Kind = KindOf(e, c) };
                i.Name = NameOf(e);
                var t = doc.GetElement(e.GetTypeId()) as ElementType;
                if (t != null) { i.Type = NameOf(t); try { i.Family = t.FamilyName ?? ""; } catch { } }
                View owner = null;
                if (e.ViewSpecific) { owner = doc.GetElement(e.OwnerViewId) as View; i.ViewName = owner == null ? null : ViewKey(owner); }
                if (i.Kind == Kind.Model || i.Kind == Kind.Annotation)
                {
                    try
                    {
                        var bb = e.get_BoundingBox(owner);
                        if (bb != null) { i.Min = bb.Min; i.Max = bb.Max; }
                    }
                    catch { }
                }
                list.Add(i);
            }
            return list;
        }

        static readonly HashSet<ViewType> HiddenViews = new HashSet<ViewType>
            { ViewType.Internal, ViewType.ProjectBrowser, ViewType.SystemBrowser, ViewType.Undefined };

        /// <summary>What a user would call an element. Everything else (sketch lines, settings, assets...) is internal data.</summary>
        Kind KindOf(Element e, Category c)
        {
            if (e is View v) return HiddenViews.Contains(v.ViewType) ? Kind.Internal : Kind.View;
            if (e.ViewSpecific || e is Viewport)
            {
                if (Ids.Of(c.Id) == (long)BuiltInCategory.OST_WeakDims) return Kind.Internal;
                return e is Dimension || e is TextNote || e is IndependentTag || e is SpatialElementTag || e is FamilyInstance || e is FilledRegion ||
                       e is DetailCurve || e is Viewport || e is ScheduleSheetInstance || e is RevisionCloud || e is ImageInstance || e is Group
                    ? Kind.Annotation : Kind.Internal;
            }
            if (c.CategoryType == CategoryType.Internal || c.CategoryType == CategoryType.AnalyticalModel) return Kind.Internal;
            if (e is HostObject || e is FamilyInstance || e is SpatialElement || e is DirectShape || e is RevitLinkInstance || e is ImportInstance ||
                e is Group || e is Level || e is Grid || e is MEPCurve) return Kind.Model;
            return c.CategoryType == CategoryType.Model && Geo.Solids(e).Count > 0 ? Kind.Model : Kind.Internal;
        }

        static string NameOf(Element e) { try { return e.Name ?? ""; } catch { return ""; } }
        static string ViewKey(View v) => v is ViewSheet s ? "Sheet|" + s.SheetNumber : v.ViewType + "|" + (v.IsTemplate ? "template|" : "") + v.Name;

        // ------------------------------------------------------------ matching

        void Compare()
        {
            Log("reading the original");
            var a = Read(_a);
            Log("reading the downgraded copy");
            var b = Read(_b);
            Log("matching " + a.Count + " with " + b.Count + " elements");
            Match(a, b);

            foreach (var i in a) CompareOne(i);

            _r.Extra = b.Where(x => !x.Taken && x.Kind != Kind.Internal).GroupBy(x => x.Category)
                .Select(g => new CountData { Category = g.Key, Count = g.Count(), Reason = "Only in the downgraded copy" })
                .OrderByDescending(x => x.Count).ToList();
        }

        static void Pair(Item a, Item b, bool newId) { a.Match = b; a.NewId = newId; b.Taken = true; }

        static void Match(List<Item> a, List<Item> b)
        {
            // 1) Same UniqueId: converters that edit the file keep it.
            var byUid = new Dictionary<string, Item>();
            foreach (var x in b) byUid[x.E.UniqueId] = x;
            foreach (var x in a)
                if (byUid.TryGetValue(x.E.UniqueId, out var y) && !y.Taken && y.CategoryId == x.CategoryId) Pair(x, y, false);

            // 2) Shapes made by BackVer carry the source UniqueId.
            var byData = new Dictionary<string, Item>();
            foreach (var x in b)
                if (!x.Taken && x.E is DirectShape ds && !string.IsNullOrEmpty(ds.ApplicationDataId)) byData[ds.ApplicationDataId] = x;
            foreach (var x in a)
                if (x.Match == null && byData.TryGetValue(x.E.UniqueId, out var y) && !y.Taken) Pair(x, y, true);

            // 3) Rebuilt elements have new IDs: match by what they are and where they are.
            string Key(Item x)
            {
                if (x.E is View v) return "V|" + ViewKey(v);
                if (x.Kind == Kind.Internal || x.E is Level || x.E is Grid) return x.Class + "|" + x.CategoryId + "|" + x.Name;
                return x.Class + "|" + x.CategoryId + "|" + x.Type + "|" + x.ViewName;
            }
            var left = b.Where(x => !x.Taken).GroupBy(Key).ToDictionary(g => g.Key, g => g.ToList());
            foreach (double reach in new[] { 0.05, 3.0 }) // exact places first, so a near neighbour cannot take them
                foreach (var x in a)
                {
                    if (x.Match != null || !left.TryGetValue(Key(x), out var pool)) continue;
                    Item best = null; double bestD = double.MaxValue;
                    foreach (var y in pool)
                    {
                        if (y.Taken) continue;
                        double d = x.Center == null && y.Center == null ? 0 : x.Center == null || y.Center == null ? double.MaxValue : x.Center.DistanceTo(y.Center);
                        if (x.E is View || x.E is Level || x.E is Grid) d = 0; // identified by name
                        if (d <= reach && d < bestD) { best = y; bestD = d; }
                        if (d == 0) break;
                    }
                    if (best != null) Pair(x, best, true);
                }

            // 4) Right place on plan but wrong height: better reported as moved than as missing.
            const double planReach = 1.0, heightReach = 35.0;
            foreach (var x in a)
            {
                if (x.Match != null || x.Kind != Kind.Model || x.Center == null || !left.TryGetValue(Key(x), out var pool)) continue;
                var best = pool.Where(y => !y.Taken && y.Center != null
                        && Math.Abs(y.Center.X - x.Center.X) <= planReach && Math.Abs(y.Center.Y - x.Center.Y) <= planReach
                        && Math.Abs(y.Center.Z - x.Center.Z) <= heightReach
                        && Math.Abs((y.Max - y.Min).X - (x.Max - x.Min).X) <= planReach && Math.Abs((y.Max - y.Min).Y - (x.Max - x.Min).Y) <= planReach)
                    .OrderBy(y => y.Center.DistanceTo(x.Center)).FirstOrDefault();
                if (best != null) Pair(x, best, true);
            }
        }

        // ------------------------------------------------------------ comparing

        void CompareOne(Item x)
        {
            bool user = x.Kind != Kind.Internal;
            if (user) _r.Checked++; else _r.InternalChecked++;
            var y = x.Match;
            if (y == null)
            {
                if (user) { _r.Missing++; Add(x, "missing", "Not found in the downgraded copy"); }
                else Internal(x, "Missing");
                return;
            }
            if (x.NewId) { if (user) _r.NewIds++; else Internal(x, "Recreated with a new ID"); }

            bool shape = y.E is DirectShape && !(x.E is DirectShape);
            var notes = new List<string>();
            if (user && !shape)
            {
                if (x.Type != y.Type) notes.Add("type is now \"" + y.Type + "\"");
                if (x.Kind == Kind.Model) CompareGeometry(x, y, notes);
            }
            int values = CompareValues(x, y, shape);

            if (!user) return;
            if (shape) { _r.Shapes++; Add(x, "shape", "Same place, but no longer a family or system element"); }
            else if (notes.Count > 0) { _r.Geometry++; Add(x, "geometry", string.Join("; ", notes)); }
            else if (values > 0) { _r.Data++; Add(x, "data", values + (values == 1 ? " parameter value changed" : " parameter values changed")); }
            else _r.Same++;
        }

        void CompareGeometry(Item x, Item y, List<string> notes)
        {
            var sa = Geo.Solids(x.E); var sb = Geo.Solids(y.E);
            if (sa.Count > 0 || sb.Count > 0)
            {
                double va = sa.Sum(s => Math.Abs(s.Volume)), vb = sb.Sum(s => Math.Abs(s.Volume));
                if (Math.Abs(va - vb) > 0.01 + VolumeTol * Math.Abs(va))
                    notes.Add("volume " + M3(va) + " → " + M3(vb) + " m³" + (va > 0.0001 ? " (" + (vb / va * 100 - 100).ToString("+0.#;-0.#") + " %)" : ""));
                else
                {
                    double fa = sa.Sum(s => s.SurfaceArea), fb = sb.Sum(s => s.SurfaceArea);
                    if (Math.Abs(fa - fb) > 0.05 + VolumeTol * fa) notes.Add("surface area " + M2(fa) + " → " + M2(fb) + " m²");
                }
            }
            if (x.Min == null || y.Min == null) return;
            double moved = Math.Max(Largest(x.Min - y.Min), Largest(x.Max - y.Max));
            if (moved > LengthTol) notes.Add("moved or resized by up to " + Math.Round(moved * 304.8) + " mm");
        }

        static double Largest(XYZ v) => Math.Max(Math.Abs(v.X), Math.Max(Math.Abs(v.Y), Math.Abs(v.Z)));
        static string M3(double ft3) => (ft3 * 0.028316846592).ToString("0.###");
        static string M2(double ft2) => (ft2 * 0.09290304).ToString("0.##");

        /// <summary>Raw values are compared, so different display units in the two files do not matter.</summary>
        int CompareValues(Item x, Item y, bool shape)
        {
            var other = new Dictionary<string, Parameter>();
            foreach (Parameter p in y.E.Parameters) { var k = ParamKey(p); if (k != null && !other.ContainsKey(k)) other[k] = p; }
            int changed = 0;
            var seen = new HashSet<string>();
            foreach (Parameter p in x.E.Parameters)
            {
                string k = ParamKey(p);
                if (k == null || !p.HasValue || !seen.Add(k)) continue;
                if (x.NewId && k == "b" + (long)(int)BuiltInParameter.IFC_GUID) continue; // follows the ID, which is already counted as new
                if (shape && k[0] == 'b') continue; // a shape has none of the built-in parameters of the family; reported once as "shape"
                _r.ValuesCompared++;
                other.TryGetValue(k, out var q);
                if (q != null && Same(p, q)) continue;
                if (q == null && Text(p, _a).Length == 0) continue;
                string va = Text(p, _a), vb = q == null ? "(parameter missing)" : Text(q, _b);
                if (SamePath(va, _a.PathName)) continue; // the sheet shows its own file path
                changed++;
                _r.ValuesChanged++;
                if (_r.Values.Count < MaxValueRows)
                    _r.Values.Add(new ValueDiff { Id = Ids.Of(x.E.Id), Category = x.Category, Name = x.Name, Parameter = p.Definition.Name, Original = va, Copy = vb, Internal = x.Kind == Kind.Internal });
            }
            return changed;
        }

        // Covered by other checks, or always different between two files.
        static readonly HashSet<long> SkipParams = new HashSet<long>(new[]
        {
            BuiltInParameter.HOST_VOLUME_COMPUTED, BuiltInParameter.HOST_AREA_COMPUTED, BuiltInParameter.ELEM_FAMILY_AND_TYPE_PARAM,
            BuiltInParameter.ELEM_FAMILY_PARAM, BuiltInParameter.ELEM_TYPE_PARAM, BuiltInParameter.SYMBOL_ID_PARAM, BuiltInParameter.HOST_ID_PARAM,
            BuiltInParameter.ELEM_PARTITION_PARAM, BuiltInParameter.EDITED_BY,
        }.Select(p => (long)(int)p));

        static string ParamKey(Parameter p)
        {
            try
            {
                if (p.IsShared) return "s" + p.GUID;
                long id = Ids.Of(p.Id);
                if (id < 0) return SkipParams.Contains(id) ? null : "b" + id;
                return "n" + p.Definition.Name;
            }
            catch { return null; }
        }

        bool Same(Parameter p, Parameter q)
        {
            if (p.StorageType != q.StorageType) return Text(p, _a) == Text(q, _b);
            switch (p.StorageType)
            {
                case StorageType.String: return (p.AsString() ?? "") == (q.AsString() ?? "");
                case StorageType.Integer: return p.AsInteger() == q.AsInteger();
                case StorageType.Double:
                    double u = p.AsDouble(), v = q.AsDouble();
                    return Math.Abs(u - v) <= 1e-5 + 1e-5 * Math.Abs(u);
                case StorageType.ElementId: return Ref(p.AsElementId(), _a) == Ref(q.AsElementId(), _b);
                default: return true;
            }
        }

        /// <summary>IDs differ between files, so a reference is compared by the name it points to.</summary>
        static string Ref(ElementId id, Document doc)
        {
            if (id == null || id == ElementId.InvalidElementId) return "";
            if (Ids.Of(id) < 0) return "#" + Ids.Of(id);
            var e = doc.GetElement(id);
            return e == null ? "" : NameOf(e);
        }

        static string Text(Parameter p, Document doc)
        {
            try
            {
                if (p.StorageType == StorageType.String) return p.AsString() ?? "";
                var s = p.AsValueString();
                if (!string.IsNullOrEmpty(s)) return s;
                return p.StorageType == StorageType.ElementId ? Ref(p.AsElementId(), doc) : p.StorageType == StorageType.Integer ? p.AsInteger().ToString() : "";
            }
            catch { return ""; }
        }

        // ------------------------------------------------------------ results

        void Internal(Item x, string reason)
        {
            var row = _r.InternalData.FirstOrDefault(c => c.Category == x.Category && c.Reason == reason);
            if (row == null) _r.InternalData.Add(row = new CountData { Category = x.Category, Reason = reason });
            row.Count++;
        }

        void Add(Item x, string status, string note)
        {
            string level = null;
            try { level = x.E.LevelId != ElementId.InvalidElementId ? NameOf(_a.GetElement(x.E.LevelId)) : null; } catch { }
            if (level == null)
                foreach (var bip in new[] { BuiltInParameter.WALL_BASE_CONSTRAINT, BuiltInParameter.INSTANCE_REFERENCE_LEVEL_PARAM, BuiltInParameter.SCHEDULE_LEVEL_PARAM })
                {
                    var id = x.E.get_Parameter(bip)?.AsElementId();
                    if (id != null && _a.GetElement(id) is Level l) { level = l.Name; break; }
                }
            var owner = x.E.ViewSpecific ? _a.GetElement(x.E.OwnerViewId) as View : null;
            if (owner != null) _views2D[Ids.Of(x.E.Id)] = Ids.Of(owner.Id);
            _r.Items.Add(new VerifyItem
            {
                Status = status, Category = x.Category, Family = x.Family, Type = x.Type, Name = x.Name, Id = Ids.Of(x.E.Id),
                NewId = x.Match == null ? -1 : Ids.Of(x.Match.E.Id), Level = level, View = owner?.Name, Note = note,
                Center = x.Center == null ? null : Geo.P(x.Center), Size = x.Min == null ? null : Geo.P(x.Max - x.Min), Flat = x.Kind != Kind.Model,
            });
        }

        /// <summary>Feeds the picture maker of the downgrade report: it only needs IDs, places and type names.</summary>
        void TakePictures()
        {
            var shown = _r.Items.Where(i => i.Status != "data").ToList();
            if (MaxImages <= 0 || shown.Count == 0) return;
            var m = new PackageModel();
            foreach (var l in new FilteredElementCollector(_a).OfClass(typeof(Level)).Cast<Level>().OrderBy(l => l.Elevation))
                m.Levels.Add(new LevelData { Id = Ids.Of(l.Id), Name = l.Name });
            var jobs = new List<Action>();
            foreach (var i in shown)
            {
                // One picture per type and result, so missing and changed items of one type are not mixed.
                string type = i.Type + "|" + i.Status;
                if (!i.Flat && i.Center != null)
                {
                    var d = new InstanceData { Id = i.Id, Category = i.Category, Family = i.Family, Type = type, LevelName = i.Status == "missing" ? null : i.Level, Center = i.Center, Size = i.Size };
                    m.Others.Add(d);
                    jobs.Add(() => i.Image = d.Image);
                }
                if (i.Status == "missing" || i.Flat)
                {
                    var lost = new LostItem { Id = i.Id, Category = i.Category, Family = i.Family, Type = type, LevelName = i.Level };
                    m.Lost.Add(lost);
                    jobs.Add(() => i.Image = i.Image ?? lost.Image);
                }
            }
            new Snapshots(_a, m, Images, MaxImages, Log, _views2D).Run();
            foreach (var j in jobs) j();
            _r.LevelImages = m.LevelImages;
        }
    }

    // ---------- report data ----------

    [DataContract]
    public class VerifyReport
    {
        [DataMember(Order = 0)] public string OriginalFile;
        [DataMember(Order = 1)] public string OriginalVersion;
        [DataMember(Order = 2)] public string CopyFile;
        [DataMember(Order = 3)] public string CopyVersion;
        [DataMember(Order = 4)] public string VerifiedAt;
        [DataMember(Order = 5)] public int Checked;
        [DataMember(Order = 6)] public int Same;
        [DataMember(Order = 7)] public int Missing;
        [DataMember(Order = 8)] public int Shapes;
        [DataMember(Order = 9)] public int Geometry;
        [DataMember(Order = 10)] public int Data;
        [DataMember(Order = 11)] public int NewIds;
        [DataMember(Order = 12)] public int ValuesCompared;
        [DataMember(Order = 13)] public int ValuesChanged;
        [DataMember(Order = 14)] public int InternalChecked;
        [DataMember(Order = 15)] public List<VerifyItem> Items = new List<VerifyItem>();
        [DataMember(Order = 16)] public List<ValueDiff> Values = new List<ValueDiff>();
        [DataMember(Order = 17)] public List<CountData> InternalData = new List<CountData>();
        [DataMember(Order = 18)] public List<CountData> Extra = new List<CountData>();
        [DataMember(Order = 19)] public List<LevelImage> LevelImages = new List<LevelImage>();
        [DataMember(Order = 20)] public List<string> Log = new List<string>();
    }

    [DataContract]
    public class VerifyItem
    {
        [DataMember(Order = 0)] public string Status;   // missing | shape | geometry | data
        [DataMember(Order = 1)] public string Category;
        [DataMember(Order = 2)] public string Family;
        [DataMember(Order = 3)] public string Type;
        [DataMember(Order = 4)] public string Name;
        [DataMember(Order = 5)] public long Id;
        [DataMember(Order = 6)] public long NewId;
        [DataMember(Order = 7)] public string Level;
        [DataMember(Order = 8)] public string View;
        [DataMember(Order = 9)] public string Note;
        [DataMember(Order = 10)] public double[] Center;
        [DataMember(Order = 11)] public double[] Size;
        [DataMember(Order = 12)] public string Image;
        [DataMember(Order = 13)] public bool Flat;      // view or 2D item
    }

    [DataContract]
    public class ValueDiff
    {
        [DataMember(Order = 0)] public long Id;
        [DataMember(Order = 1)] public string Category;
        [DataMember(Order = 2)] public string Name;
        [DataMember(Order = 3)] public string Parameter;
        [DataMember(Order = 4)] public string Original;
        [DataMember(Order = 5)] public string Copy;
        [DataMember(Order = 6)] public bool Internal;   // settings and other data without a place in the model
    }
}
