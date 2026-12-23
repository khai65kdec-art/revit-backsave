using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;

namespace RevitBackVer
{
    /// <summary>
    /// Finds walls whose elevation is not a plain rectangle (edited profile, attached or cut top, embedded
    /// curtain wall) and returns the real outline. Doors, windows and rectangular openings are left out,
    /// because they are rebuilt separately and cut the wall themselves. They are deleted inside a
    /// transaction that is always rolled back, so the source model does not change.
    /// </summary>
    public class WallProfiles
    {
        const double Tol = 0.005; // ft
        readonly Document _doc;
        readonly Action<string> _log;

        /// <summary>Volume of each wall without its doors, windows and rectangular openings (ft3), filled by Read.</summary>
        public readonly Dictionary<long, double> GrossVolumes = new Dictionary<long, double>();

        /// <summary>Rectangle each door or window cuts in its wall (x1 y1 z1 x2 y2 z2), filled by Read.</summary>
        public readonly Dictionary<long, double[]> Holes = new Dictionary<long, double[]>();

        public WallProfiles(Document doc, Action<string> log) { _doc = doc; _log = log; }

        public Dictionary<long, List<CurveData>> Read(List<Wall> walls, IEnumerable<ElementId> openings)
        {
            var result = new Dictionary<long, List<CurveData>>();
            var basic = walls.Where(w => w.WallType.Kind == WallKind.Basic && w.Location is LocationCurve).ToList();
            if (_doc.IsReadOnly) { _log("wall outlines not checked: document is read-only"); return result; }
            using (var t = new Transaction(_doc, "BackVer: read wall outlines"))
            {
                t.Start();
                try
                {
                    var inserts = basic.SelectMany(w => w.FindInserts(false, false, false, false)).Where(i => _doc.GetElement(i) is FamilyInstance)
                        .Concat(openings).Distinct().ToList();
                    var cut = new Dictionary<ElementId, (List<XYZ> Corners, List<(long Id, BoundingBoxXYZ Box)> Inserts)>();
                    foreach (var w in basic)
                    {
                        var families = w.FindInserts(false, false, false, false).Select(i => _doc.GetElement(i)).OfType<FamilyInstance>()
                            .Select(f => (Ids.Of(f.Id), f.get_BoundingBox(null))).Where(f => f.Item2 != null).ToList();
                        if (families.Count > 0) cut[w.Id] = (Corners(w), families);
                    }
                    Remove(inserts);
                    _doc.Regenerate();
                    foreach (var w in basic)
                    {
                        if (!w.IsValidObject) continue;
                        try
                        {
                            GrossVolumes[Ids.Of(w.Id)] = Geo.Volume(w);
                            if (cut.TryGetValue(w.Id, out var c)) FindHoles(w, c.Corners, c.Inserts);
                            var p = ((LocationCurve)w.Location).Curve is Line ? Outline(w) : null;
                            if (p != null) result[Ids.Of(w.Id)] = p;
                        }
                        catch (Exception ex) { _log("wall " + Ids.Of(w.Id) + ": outline not read (" + ex.Message + ")"); }
                    }
                }
                finally { t.RollBack(); }
            }
            return result;
        }

        void Remove(List<ElementId> ids)
        {
            if (ids.Count == 0) return;
            using (var st = new SubTransaction(_doc))
            {
                st.Start();
                try { _doc.Delete(ids); st.Commit(); return; }
                catch { st.RollBack(); }
            }
            // One element refused: delete the others one by one.
            foreach (var id in ids)
                using (var st = new SubTransaction(_doc))
                {
                    st.Start();
                    try { if (_doc.GetElement(id) != null) _doc.Delete(id); st.Commit(); }
                    catch { st.RollBack(); }
                }
        }

        /// <summary>The profile as it was drawn, without the effect of joins. Null when it was never edited.</summary>
        public static List<CurveData> Sketch(Wall w)
        {
            if (!(w.Document.GetElement(w.SketchId) is Sketch sketch)) return null;
            var data = sketch.Profile.Cast<CurveArray>().SelectMany(a => a.Cast<Curve>()).Select(Geo.Curve).ToList();
            return data.Count < 2 || data.Contains(null) ? null : data;
        }

        /// <summary>The larger side of the wall when each side is one flat face, otherwise null.</summary>
        static PlanarFace Side(Wall w)
        {
            return new[] { ShellLayerType.Exterior, ShellLayerType.Interior }
                .Select(s => HostObjectUtils.GetSideFaces(w, s).Select(r => w.GetGeometryObjectFromReference(r)).OfType<PlanarFace>().ToList())
                .Where(l => l.Count == 1 && Math.Abs(l[0].FaceNormal.Z) < 1e-6)
                .Select(l => l[0]).OrderByDescending(f => f.Area).FirstOrDefault();
        }

        /// <summary>Corner points of the wall side, as distance along the wall (X) and height (Z). Empty when it has no single flat side.</summary>
        static List<XYZ> Corners(Wall w)
        {
            try
            {
                if (!(((LocationCurve)w.Location).Curve is Line line)) return new List<XYZ>();
                var face = Side(w);
                if (face == null) return new List<XYZ>();
                return face.GetEdgesAsCurveLoops().SelectMany(l => l).Select(c => c.GetEndPoint(0))
                    .Select(p => new XYZ((p - line.GetEndPoint(0)).DotProduct(line.Direction), 0, p.Z)).ToList();
            }
            catch { return new List<XYZ>(); }
        }

        /// <summary>Corners that disappear when the doors and windows are deleted belong to the holes these made.</summary>
        void FindHoles(Wall w, List<XYZ> before, List<(long Id, BoundingBoxXYZ Box)> inserts)
        {
            if (before.Count == 0) return;
            var after = Corners(w);
            var gone = before.Where(p => !after.Any(q => q.DistanceTo(p) < Tol)).ToList();
            var line = (Line)((LocationCurve)w.Location).Curve;
            XYZ start = line.GetEndPoint(0), dir = line.Direction;
            const double margin = 0.1;
            foreach (var (id, box) in inserts)
            {
                var xs = new[] { box.Min.X, box.Max.X }.SelectMany(x => new[] { box.Min.Y, box.Max.Y }.Select(y => (new XYZ(x, y, start.Z) - start).DotProduct(dir))).ToList();
                var mine = gone.Where(p => p.X > xs.Min() - margin && p.X < xs.Max() + margin && p.Z > box.Min.Z - margin && p.Z < box.Max.Z + margin).ToList();
                if (mine.Count < 3) continue;
                XYZ a = start + dir * mine.Min(p => p.X), b = start + dir * mine.Max(p => p.X);
                double z1 = mine.Min(p => p.Z), z2 = mine.Max(p => p.Z);
                if (a.DistanceTo(b) > Tol && z2 - z1 > Tol) Holes[id] = new[] { a.X, a.Y, z1, b.X, b.Y, z2 };
            }
        }

        /// <summary>Null when the wall is a plain rectangle or its outline cannot be read (the volume check then reports it).</summary>
        List<CurveData> Outline(Wall w)
        {
            var line = (Line)((LocationCurve)w.Location).Curve;
            XYZ start = line.GetEndPoint(0), dir = line.Direction;
            double length = line.Length;
            var face = Side(w);
            if (face == null) { _log("wall " + Ids.Of(w.Id) + ": outline not read (its sides are not one flat face)"); return null; }

            var loops = face.GetEdgesAsCurveLoops();
            // Joins make the face a little longer or shorter than the wall line; pull those ends back to it. Only the
            // ends: a window or curtain wall close to the end keeps its distance.
            var along = loops.SelectMany(l => l).Select(c => (c.GetEndPoint(0) - start).DotProduct(dir)).ToList();
            double first = along.Min(), last = along.Max(), reach = 3 * w.Width + Tol;
            XYZ Place(XYZ p)
            {
                double x = (p - start).DotProduct(dir);
                if (Math.Abs(first) <= reach && x <= Math.Max(first, 0) + Tol) x = 0;
                else if (Math.Abs(last - length) <= reach && x >= Math.Min(last, length) - Tol) x = length;
                var q = start + dir * x;
                return new XYZ(q.X, q.Y, p.Z);
            }

            var curves = new List<Curve>();
            double area = 0;
            foreach (var loop in loops)
            {
                // Each entry is where an edge starts, plus its middle point when it is an arc. An edge ends where the
                // next one starts, so the loop stays closed after points have been moved or dropped.
                var edges = new List<(XYZ From, XYZ Mid)>();
                foreach (var c in loop)
                {
                    if (!(c is Line) && !(c is Arc)) { _log("wall " + Ids.Of(w.Id) + ": outline not read (edge is a " + c.GetType().Name + ")"); return null; }
                    edges.Add((Place(c.GetEndPoint(0)), c is Arc ? Place(c.Evaluate(0.5, true)) : null));
                }
                Clean(edges);
                if (edges.Count < 2) continue;
                var pts = new List<XYZ>();
                for (int i = 0; i < edges.Count; i++)
                {
                    XYZ a = edges[i].From, b = edges[(i + 1) % edges.Count].From;
                    var c = edges[i].Mid == null ? (Curve)Line.CreateBound(a, b) : Arc.Create(a, b, edges[i].Mid);
                    curves.Add(c);
                    var t = c.Tessellate();
                    pts.AddRange(t.Take(t.Count - 1));
                }
                area = Area(pts, start, dir); // only used when there is a single loop
            }
            double height = w.get_Parameter(BuiltInParameter.WALL_USER_HEIGHT_PARAM)?.AsDouble() ?? 0;
            if (loops.Count == 1 && Math.Abs(area - length * height) <= length * height * 0.002) return null;
            var data = curves.Select(Geo.Curve).ToList();
            return data.Count < 3 || data.Contains(null) ? null : data;
        }

        /// <summary>Drops edges that became too short, and corners that lie on a straight line or fold back on themselves.</summary>
        static void Clean(List<(XYZ From, XYZ Mid)> edges)
        {
            for (int i = 0; i < edges.Count && edges.Count > 2;)
            {
                int prev = (i + edges.Count - 1) % edges.Count, next = (i + 1) % edges.Count;
                XYZ a = edges[prev].From, b = edges[i].From, c = edges[next].From;
                bool tooShort = b.DistanceTo(c) <= Tol;
                bool straight = edges[prev].Mid == null && edges[i].Mid == null && a.DistanceTo(b) > Tol && !tooShort
                    && (b - a).Normalize().CrossProduct((c - b).Normalize()).GetLength() < 1e-4;
                if (!tooShort && !straight) { i++; continue; }
                edges.RemoveAt(i);
                i = 0;
            }
        }

        static double Area(List<XYZ> pts, XYZ start, XYZ dir)
        {
            double s = 0;
            for (int i = 0; i < pts.Count; i++)
            {
                XYZ a = pts[i], b = pts[(i + 1) % pts.Count];
                s += (a - start).DotProduct(dir) * b.Z - (b - start).DotProduct(dir) * a.Z;
            }
            return Math.Abs(s) / 2;
        }
    }
}
