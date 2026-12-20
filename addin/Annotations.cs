using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Architecture;

namespace RevitBackSave
{
    /// <summary>Reads 2D content of views: text notes, detail lines, filled regions, tags, room tags, detail components.</summary>
    public static class AnnoIO
    {
        /// <summary>Null when the element kind is not supported (it then goes to the lost list).</summary>
        public static AnnoData Export(Element e, Document doc)
        {
            var view = doc.GetElement(e.OwnerViewId) as View;
            if (view == null) return null;
            var d = new AnnoData
            {
                Id = Ids.Of(e.Id), UniqueId = e.UniqueId, ViewId = Ids.Of(view.Id), ViewName = view.Name,
                Category = e.Category?.Name,
            };
            try
            {
                switch (e)
                {
                    case TextNote tn:
                        d.Kind = "Text"; d.Point = Geo.P(tn.Coord); d.Text = tn.Text; d.Width = tn.Width;
                        d.TypeName = tn.TextNoteType?.Name; d.Align = tn.HorizontalAlignment.ToString();
                        d.Rotation = Angle(view.RightDirection, tn.BaseDirection, view.ViewDirection);
                        break;
                    case FilledRegion fr:
                        d.Kind = "Region"; d.TypeName = doc.GetElement(fr.GetTypeId())?.Name;
                        foreach (var loop in fr.GetBoundaries())
                        {
                            var l = new List<CurveData>();
                            foreach (var c in loop) { var cd = Geo.Curve(c); if (cd == null) return null; l.Add(cd); }
                            d.Loops.Add(l);
                        }
                        break;
                    case DetailCurve dc:
                        d.Kind = "Curve"; d.Curve = Geo.Curve(dc.GeometryCurve);
                        if (d.Curve == null) return null;
                        d.LineStyle = (dc.LineStyle as GraphicsStyle)?.Name;
                        break;
                    case RoomTag rt:
                        d.Kind = "RoomTag"; d.TaggedId = Ids.Of(rt.TaggedLocalRoomId);
                        d.Point = Geo.P((rt.Location as LocationPoint)?.Point ?? rt.TagHeadPosition);
                        Type(doc, rt, d);
                        break;
                    case IndependentTag t:
                        d.Kind = "Tag";
                        var ids = t.GetTaggedLocalElementIds();
                        if (ids.Count == 0) return null;
                        d.TaggedId = Ids.Of(ids.First());
                        d.Point = Geo.P(t.TagHeadPosition); d.Leader = t.HasLeader; d.Orientation = t.TagOrientation.ToString();
                        Type(doc, t, d);
                        break;
                    case FamilyInstance fi:
                        d.Kind = "Detail"; d.FamilyName = fi.Symbol.Family.Name; d.TypeName = fi.Symbol.Name;
                        d.FacingFlipped = fi.FacingFlipped; d.HandFlipped = fi.HandFlipped;
                        if (fi.Location is LocationPoint lp) { d.Point = Geo.P(lp.Point); try { d.Rotation = lp.Rotation; } catch { } }
                        else if (fi.Location is LocationCurve lc) { d.Curve = Geo.Curve(lc.Curve); if (d.Curve == null) return null; }
                        else return null;
                        break;
                    default:
                        return null;
                }
            }
            catch { return null; }
            d.Params = Params.Read(e, doc);
            return d;
        }

        static void Type(Document doc, Element e, AnnoData d)
        {
            if (doc.GetElement(e.GetTypeId()) is FamilySymbol fs) { d.FamilyName = fs.Family.Name; d.TypeName = fs.Name; }
        }

        static double Angle(XYZ from, XYZ to, XYZ axis)
        {
            double a = from.AngleOnPlaneTo(to, axis);
            return a > Math.PI ? a - 2 * Math.PI : a;
        }
    }

    public partial class Importer
    {
        void ImportAnnotations()
        {
            var textTypes = OfClass<TextNoteType>().ToList();
            var regionTypes = OfClass<FilledRegionType>().ToList();
            Category lines = null;
            try { lines = _doc.Settings.Categories.get_Item(BuiltInCategory.OST_Lines); } catch { }

            foreach (var a in _m.Annotations)
            {
                var view = Mapped(a.ViewId) is ElementId vid ? _doc.GetElement(vid) as View : null;
                string label = a.Kind == "Text" ? "Text: " + Short(a.Text) : a.Kind + (a.TypeName != null ? ": " + a.TypeName : "");
                if (view == null) { AddAnno(a, label, "failed", null, "view '" + a.ViewName + "' was not recreated"); continue; }
                ElementId newId = Create("BackSave: " + a.Kind, () =>
                {
                    switch (a.Kind)
                    {
                        case "Text":
                        {
                            var type = textTypes.FirstOrDefault(t => t.Name == a.TypeName)?.Id ?? _doc.GetDefaultElementTypeId(ElementTypeGroup.TextNoteType);
                            var opt = new TextNoteOptions(type) { Rotation = a.Rotation };
                            if (Enum.TryParse(a.Align, out HorizontalTextAlignment ha)) opt.HorizontalAlignment = ha;
                            try { return TextNote.Create(_doc, view.Id, Geo.X(a.Point), a.Width, a.Text ?? "", opt); }
                            catch { return TextNote.Create(_doc, view.Id, Geo.X(a.Point), a.Text ?? "", opt); }
                        }
                        case "Curve":
                        {
                            var dc = _doc.Create.NewDetailCurve(view, Geo.Curve(a.Curve));
                            if (a.LineStyle != null && lines != null)
                            {
                                var sub = lines.SubCategories.Cast<Category>().FirstOrDefault(c => c.Name == a.LineStyle);
                                var gs = sub?.GetGraphicsStyle(GraphicsStyleType.Projection);
                                if (gs != null) dc.LineStyle = gs;
                            }
                            return dc;
                        }
                        case "Region":
                        {
                            var type = regionTypes.FirstOrDefault(t => t.Name == a.TypeName) ?? regionTypes.FirstOrDefault() ?? throw new Exception("no filled region type");
                            var loops = a.Loops.Select(l => CurveLoop.Create(l.Select(Geo.Curve).ToList())).ToList();
                            return FilledRegion.Create(_doc, type.Id, view.Id, loops);
                        }
                        case "RoomTag":
                        {
                            var room = Mapped(a.TaggedId) ?? throw new Exception("tagged room was not rebuilt");
                            if (!(view is ViewPlan)) throw new Exception("room tags need a plan view");
                            var tag = _doc.Create.NewRoomTag(new LinkElementId(room), new UV(a.Point[0], a.Point[1]), view.Id);
                            var sym = FindTagSymbol(a);
                            if (sym != null) tag.ChangeTypeId(sym.Id);
                            return tag;
                        }
                        case "Tag":
                        {
                            var host = Mapped(a.TaggedId) is ElementId hid ? _doc.GetElement(hid) : null;
                            if (host == null) throw new Exception("tagged element was not rebuilt");
                            var orient = Enum.TryParse(a.Orientation, out TagOrientation o) ? o : TagOrientation.Horizontal;
                            var sym = FindTagSymbol(a);
                            var reference = new Reference(host);
                            return sym != null
                                ? IndependentTag.Create(_doc, sym.Id, view.Id, reference, a.Leader, orient, Geo.X(a.Point))
                                : IndependentTag.Create(_doc, view.Id, reference, a.Leader, TagMode.TM_ADDBY_CATEGORY, orient, Geo.X(a.Point));
                        }
                        case "Detail":
                        {
                            var sym = FindSymbol(new InstanceData { FamilyName = a.FamilyName, TypeName = a.TypeName, TypeParams = new List<ParamData>() })
                                      ?? throw new Exception("detail family '" + a.FamilyName + "' not available in this Revit version");
                            FamilyInstance fi;
                            if (a.Curve != null) fi = _doc.Create.NewFamilyInstance((Line)Geo.Curve(a.Curve), sym, view);
                            else
                            {
                                fi = _doc.Create.NewFamilyInstance(Geo.X(a.Point), sym, view);
                                _doc.Regenerate();
                                if (Math.Abs(a.Rotation) > 1e-7 && fi.Location is LocationPoint lp)
                                    ElementTransformUtils.RotateElement(_doc, fi.Id, Line.CreateBound(lp.Point, lp.Point + view.ViewDirection), a.Rotation - lp.Rotation);
                            }
                            if (fi.CanFlipFacing && fi.FacingFlipped != a.FacingFlipped) fi.flipFacing();
                            if (fi.CanFlipHand && fi.HandFlipped != a.HandFlipped) fi.flipHand();
                            return fi;
                        }
                    }
                    throw new Exception("unsupported");
                });
                if (newId == null) { AddAnno(a, label, "failed", null, _lastError); continue; }
                AddAnno(a, label, "native", newId, null);
                var el = _doc.GetElement(newId);
                Tx("BackSave: annotation parameters", () =>
                {
                    foreach (var p in a.Params)
                        if (!p.ReadOnly && !Params.Skip.Contains(p.BuiltIn) && p.Storage != "ElementId")
                            Params.Apply(Params.Find(el, p), p, ResolveRef);
                });
            }
        }

        FamilySymbol FindTagSymbol(AnnoData a)
        {
            if (a.FamilyName == null) return null;
            try { return FindSymbol(new InstanceData { FamilyName = a.FamilyName, TypeName = a.TypeName, TypeParams = new List<ParamData>() }); }
            catch { return null; }
        }

        static string Short(string s)
        {
            s = (s ?? "").Replace("\r", " ").Replace("\n", " ");
            return s.Length > 40 ? s.Substring(0, 40) + "…" : s;
        }

        void AddAnno(AnnoData a, string label, string status, ElementId newId, string note)
        {
            Report.Items.Add(new ReportItem
            {
                SourceId = a.Id, UniqueId = a.UniqueId, Category = a.Category, Name = label, Status = status,
                NewId = newId != null ? Ids.Of(newId) : -1, Note = note, Family = a.FamilyName, Type = a.TypeName,
                Center = a.Point, Image = a.Image, View = a.ViewName,
            });
            if (status == "native") Report.Native++; else Report.Failed++;
            if (newId != null) _map[a.Id] = newId;
        }
    }
}
