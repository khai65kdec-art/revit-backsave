using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Serialization.Json;
using System.Text;
using Autodesk.Revit.DB;

namespace RevitBackVer
{
    public static class Ids
    {
        public static long Of(ElementId id)
        {
            if (id == null) return -1;
#if REVIT2024_OR_GREATER
            return id.Value;
#else
            return id.IntegerValue;
#endif
        }

        public static ElementId To(long v)
        {
#if REVIT2024_OR_GREATER
            return new ElementId(v);
#else
            return new ElementId((int)v);
#endif
        }
    }

    public static class Json
    {
        public static void Write<T>(Stream s, T obj)
        {
            var ser = new DataContractJsonSerializer(typeof(T));
            ser.WriteObject(s, obj);
        }

        public static T Read<T>(Stream s)
        {
            var ser = new DataContractJsonSerializer(typeof(T));
            return (T)ser.ReadObject(s);
        }

        public static void WriteFile<T>(string path, T obj)
        {
            using (var fs = File.Create(path)) Write(fs, obj);
        }
    }

    public static class Geo
    {
        public static double[] P(XYZ p) => new[] { Math.Round(p.X, 7), Math.Round(p.Y, 7), Math.Round(p.Z, 7) };
        public static XYZ X(double[] a) => new XYZ(a[0], a[1], a[2]);

        /// <summary>Total volume of the visible solids of an element (ft3), 0 when it has none.</summary>
        public static double Volume(Element e) => Solids(e).Sum(s => Math.Abs(s.Volume));

        /// <summary>Every visible solid of an element at fine detail, in model coordinates.</summary>
        public static List<Solid> Solids(Element e)
        {
            var list = new List<Solid>();
            void Walk(GeometryElement ge)
            {
                foreach (GeometryObject go in ge)
                {
                    if (go is Solid s) { if (s.Faces.Size > 0) list.Add(s); }
                    else if (go is GeometryInstance gi) { var inst = gi.GetInstanceGeometry(); if (inst != null) Walk(inst); }
                }
            }
            try { var g = e.get_Geometry(new Options { DetailLevel = ViewDetailLevel.Fine }); if (g != null) Walk(g); }
            catch { list.Clear(); }
            return list;
        }

        /// <summary>Line or arc to data; null for unsupported curve types.</summary>
        public static CurveData Curve(Curve c)
        {
            if (c == null || !c.IsBound) return null;
            if (c is Line)
                return new CurveData { Kind = "Line", P0 = P(c.GetEndPoint(0)), P1 = P(c.GetEndPoint(1)) };
            if (c is Arc)
                return new CurveData { Kind = "Arc", P0 = P(c.GetEndPoint(0)), P1 = P(c.GetEndPoint(1)), Mid = P(c.Evaluate(0.5, true)) };
            return null;
        }

        public static Curve Curve(CurveData d)
        {
            if (d == null) return null;
            if (d.Kind == "Arc") return Arc.Create(X(d.P0), X(d.P1), X(d.Mid));
            return Line.CreateBound(X(d.P0), X(d.P1));
        }
    }

    /// <summary>
    /// Binary geometry format, one entry per element:
    ///   int partCount; per part: string material; int vertexCount; double[3*n]; int triCount; int[3*m]
    /// </summary>
    public class MeshPart
    {
        public string Material = "";
        public List<XYZ> Vertices = new List<XYZ>();
        public List<int> Triangles = new List<int>();
    }

    public static class GeometryIO
    {
        public static List<MeshPart> Extract(Element e, Document doc)
        {
            var parts = new Dictionary<string, MeshPart>();
            var opt = new Options { DetailLevel = ViewDetailLevel.Fine, ComputeReferences = false, IncludeNonVisibleObjects = false };
            GeometryElement ge;
            try { ge = e.get_Geometry(opt); } catch { return new List<MeshPart>(); }
            if (ge == null) return new List<MeshPart>();
            Walk(ge, doc, parts, e.Category != null ? CategoryMaterial(e) : "");
            return parts.Values.Where(p => p.Triangles.Count > 0).ToList();
        }

        static string CategoryMaterial(Element e)
        {
            try
            {
                var m = e.Category.Material;
                return m != null ? m.Name : "";
            }
            catch { return ""; }
        }

        static MeshPart Part(Dictionary<string, MeshPart> parts, string mat)
        {
            mat = mat ?? "";
            if (!parts.TryGetValue(mat, out var p)) { p = new MeshPart { Material = mat }; parts[mat] = p; }
            return p;
        }

        static string MatName(Document doc, ElementId id, string fallback)
        {
            if (id == null || id == ElementId.InvalidElementId) return fallback;
            var m = doc.GetElement(id) as Material;
            return m != null ? m.Name : fallback;
        }

        static void Walk(GeometryElement ge, Document doc, Dictionary<string, MeshPart> parts, string fallbackMat)
        {
            foreach (GeometryObject go in ge)
            {
                if (go is Solid solid)
                {
                    if (solid.Faces.Size == 0 || solid.Volume <= 0 && solid.SurfaceArea <= 0) continue;
                    foreach (Face f in solid.Faces)
                    {
                        Mesh m;
                        try { m = f.Triangulate(); } catch { continue; }
                        if (m != null) AddMesh(Part(parts, MatName(doc, f.MaterialElementId, fallbackMat)), m);
                    }
                }
                else if (go is Mesh mesh)
                {
                    AddMesh(Part(parts, MatName(doc, mesh.MaterialElementId, fallbackMat)), mesh);
                }
                else if (go is GeometryInstance gi)
                {
                    GeometryElement inst;
                    try { inst = gi.GetInstanceGeometry(); } catch { continue; }
                    if (inst != null) Walk(inst, doc, parts, fallbackMat);
                }
            }
        }

        static void AddMesh(MeshPart p, Mesh m)
        {
            int baseIdx = p.Vertices.Count;
            foreach (XYZ v in m.Vertices) p.Vertices.Add(v);
            for (int i = 0; i < m.NumTriangles; i++)
            {
                MeshTriangle t = m.get_Triangle(i);
                p.Triangles.Add(baseIdx + (int)t.get_Index(0));
                p.Triangles.Add(baseIdx + (int)t.get_Index(1));
                p.Triangles.Add(baseIdx + (int)t.get_Index(2));
            }
        }

        public static byte[] Write(List<MeshPart> parts)
        {
            using (var ms = new MemoryStream())
            using (var w = new BinaryWriter(ms, Encoding.UTF8))
            {
                w.Write(parts.Count);
                foreach (var p in parts)
                {
                    w.Write(p.Material ?? "");
                    w.Write(p.Vertices.Count);
                    foreach (var v in p.Vertices) { w.Write(v.X); w.Write(v.Y); w.Write(v.Z); }
                    w.Write(p.Triangles.Count / 3);
                    foreach (var i in p.Triangles) w.Write(i);
                }
                w.Flush();
                return ms.ToArray();
            }
        }

        public static List<MeshPart> Read(Stream s)
        {
            var parts = new List<MeshPart>();
            using (var r = new BinaryReader(s, Encoding.UTF8))
            {
                int n = r.ReadInt32();
                for (int k = 0; k < n; k++)
                {
                    var p = new MeshPart { Material = r.ReadString() };
                    int vc = r.ReadInt32();
                    for (int i = 0; i < vc; i++) p.Vertices.Add(new XYZ(r.ReadDouble(), r.ReadDouble(), r.ReadDouble()));
                    int tc = r.ReadInt32();
                    for (int i = 0; i < tc * 3; i++) p.Triangles.Add(r.ReadInt32());
                    parts.Add(p);
                }
            }
            return parts;
        }
    }

    public static class Params
    {
        /// <summary>Read every parameter with a value. Includes read-only ones (kept in the package as data).</summary>
        public static List<ParamData> Read(Element e, Document doc)
        {
            var list = new List<ParamData>();
            if (e == null) return list;
            var seen = new HashSet<string>();
            foreach (Parameter p in e.Parameters)
            {
                try
                {
                    if (p == null || p.Definition == null || !p.HasValue) continue;
                    var d = new ParamData
                    {
                        Name = p.Definition.Name,
                        Storage = p.StorageType.ToString(),
                        ReadOnly = p.IsReadOnly,
                        Display = SafeValueString(p),
                    };
                    if (p.Definition is InternalDefinition idf && idf.BuiltInParameter != BuiltInParameter.INVALID)
                        d.BuiltIn = (int)idf.BuiltInParameter;
                    if (p.IsShared) d.Guid = p.GUID.ToString();
                    try { d.DataType = p.Definition.GetDataType()?.TypeId; } catch { }
                    switch (p.StorageType)
                    {
                        case StorageType.String: d.S = p.AsString(); break;
                        case StorageType.Double: d.D = p.AsDouble(); break;
                        case StorageType.Integer: d.I = p.AsInteger(); break;
                        case StorageType.ElementId:
                            d.I = Ids.Of(p.AsElementId());
                            var re = doc.GetElement(p.AsElementId());
                            d.RefName = re?.Name;
                            break;
                        default: continue;
                    }
                    string key = d.BuiltIn != 0 ? "b" + d.BuiltIn : (d.Guid ?? "n" + d.Name);
                    if (!seen.Add(key)) continue;
                    list.Add(d);
                }
                catch { /* some parameters throw on access; ignore them */ }
            }
            return list;
        }

        static string SafeValueString(Parameter p)
        {
            try { return p.AsValueString() ?? (p.StorageType == StorageType.String ? p.AsString() : null); }
            catch { return null; }
        }

        public static Parameter Find(Element e, ParamData d)
        {
            Parameter p = null;
            try
            {
                if (d.BuiltIn != 0) p = e.get_Parameter((BuiltInParameter)d.BuiltIn);
                if (p == null && d.Guid != null) p = e.get_Parameter(new Guid(d.Guid));
                if (p == null && d.BuiltIn == 0) p = e.LookupParameter(d.Name);
            }
            catch { }
            return p;
        }

        /// <summary>Write a value. Returns true if the parameter accepted it.</summary>
        public static bool Apply(Parameter p, ParamData d, Func<ParamData, ElementId> resolveRef)
        {
            if (p == null || p.IsReadOnly) return false;
            try
            {
                if (p.StorageType.ToString() == d.Storage)
                {
                    switch (p.StorageType)
                    {
                        case StorageType.String: return p.Set(d.S ?? "");
                        case StorageType.Double: return p.Set(d.D);
                        case StorageType.Integer: return p.Set((int)d.I);
                        case StorageType.ElementId:
                            var id = resolveRef?.Invoke(d);
                            return id != null && id != ElementId.InvalidElementId && p.Set(id);
                    }
                }
                // Storage type changed between versions: fall back to the display text.
                if (p.StorageType == StorageType.String) return p.Set(d.Display ?? d.S ?? "");
                if (d.Display != null) return p.SetValueString(d.Display);
            }
            catch { }
            return false;
        }

        // Built-in parameters that are handled explicitly by the importer or must not be copied blindly.
        public static readonly HashSet<int> Skip = new HashSet<int>
        {
            (int)BuiltInParameter.ELEM_FAMILY_AND_TYPE_PARAM,
            (int)BuiltInParameter.ELEM_FAMILY_PARAM,
            (int)BuiltInParameter.ELEM_TYPE_PARAM,
            (int)BuiltInParameter.SYMBOL_ID_PARAM,
            (int)BuiltInParameter.ELEM_PARTITION_PARAM,
            (int)BuiltInParameter.WALL_BASE_CONSTRAINT,
            (int)BuiltInParameter.WALL_HEIGHT_TYPE,
            (int)BuiltInParameter.LEVEL_PARAM,
            (int)BuiltInParameter.FAMILY_LEVEL_PARAM,
            (int)BuiltInParameter.SCHEDULE_LEVEL_PARAM,
            (int)BuiltInParameter.HOST_ID_PARAM,
            (int)BuiltInParameter.PHASE_CREATED,
            (int)BuiltInParameter.PHASE_DEMOLISHED,
            (int)BuiltInParameter.DESIGN_OPTION_ID,
            (int)BuiltInParameter.ROOM_LEVEL_ID,
            (int)BuiltInParameter.ROOM_UPPER_LEVEL,
            (int)BuiltInParameter.WALL_KEY_REF_PARAM,
        };
    }
}
