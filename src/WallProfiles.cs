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
                    Remove(inserts);
                    _doc.Regenerate();
                    foreach (var w in basic)
                    {
                        if (!w.IsValidObject) continue;
                        try
                        {
                            GrossVolumes[Ids.Of(w.Id)] = Geo.Volume(w);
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

        /// <summary>Null when the wall is a plain rectangle or its outline cannot be read (the volume check then reports it).</summary>
        List<CurveData> Outline(Wall w)
        {
            var line = (Line)((LocationCurve)w.Location).Curve;
            XYZ start = line.GetEndPoint(0), dir = line.Direction;
            double length = line.Length;
            var face = new[] { ShellLayerType.Exterior, ShellLayerType.Interior }
                .Select(s => HostObjectUtils.GetSideFaces(w, s).Select(r => w.GetGeometryObjectFromReference(r)).OfType<PlanarFace>().ToList())
                .Where(l => l.Count == 1 && Math.Abs(l[0].FaceNormal.Z) < 1e-6)
                .Select(l => l[0]).OrderByDescending(f => f.Area).FirstOrDefault();
            if (face == null) { _log("wall " + Ids.Of(w.Id) + ": outline not read (its sides are not one flat face)"); return null; }

            // Joins make the face a little longer or shorter than the wall line; pull those ends back to it.
            XYZ Place(XYZ p)
            {
                double x = (p - start).DotProduct(dir);
                if (Math.Abs(x) <= w.Width + Tol) x = 0;
                else if (Math.Abs(x - length) <= w.Width + Tol) x = length;
                var q = start + dir * x;
                return new XYZ(q.X, q.Y, p.Z);
            }

            var curves = new List<Curve>();
            double area = 0;
            var loops = face.GetEdgesAsCurveLoops();
            foreach (var loop in loops)
            {
                var pts = new List<XYZ>();
                foreach (var c in loop)
                {
                    XYZ a = Place(c.GetEndPoint(0)), b = Place(c.GetEndPoint(1));
                    if (c is Line)
                    {
                        pts.Add(a);
                        if (a.DistanceTo(b) > Tol) curves.Add(Line.CreateBound(a, b));
                    }
                    else if (c is Arc arc)
                    {
                        curves.Add(Arc.Create(a, b, Place(arc.Evaluate(0.5, true))));
                        pts.AddRange(arc.Tessellate().Take(arc.Tessellate().Count - 1).Select(Place));
                    }
                    else return null;
                }
                area = Area(pts, start, dir); // only used when there is a single loop
            }
            double height = w.get_Parameter(BuiltInParameter.WALL_USER_HEIGHT_PARAM)?.AsDouble() ?? 0;
            if (loops.Count == 1 && Math.Abs(area - length * height) <= length * height * 0.002) return null;
            var data = curves.Select(Geo.Curve).ToList();
            return data.Count < 3 || data.Contains(null) ? null : data;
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
