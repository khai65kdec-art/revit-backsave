using System.Collections.Generic;
using System.Runtime.Serialization;

namespace RevitBackVer
{
    // Package format (.rbk = zip):
    //   model.json      -> PackageModel (everything except meshes)
    //   geom/<id>.bin   -> tessellated geometry of one element (see GeometryIO)
    // All lengths are Revit internal units (feet), angles in radians.

    [DataContract]
    public class PackageModel
    {
        [DataMember(Order = 0)] public int FormatVersion = 1;
        [DataMember(Order = 1)] public string SourceFile;
        [DataMember(Order = 2)] public string SourceRevitVersion;
        [DataMember(Order = 3)] public string ExportedAt;
        [DataMember(Order = 4)] public bool SourceWorkshared;
        [DataMember(Order = 5)] public List<ParamData> ProjectInfo = new List<ParamData>();
        [DataMember(Order = 6)] public List<MaterialData> Materials = new List<MaterialData>();
        [DataMember(Order = 7)] public List<LevelData> Levels = new List<LevelData>();
        [DataMember(Order = 8)] public List<GridData> Grids = new List<GridData>();
        [DataMember(Order = 9)] public List<HostTypeData> HostTypes = new List<HostTypeData>();
        [DataMember(Order = 10)] public List<WallData> Walls = new List<WallData>();
        [DataMember(Order = 11)] public List<SlabData> Slabs = new List<SlabData>();
        [DataMember(Order = 12)] public List<InstanceData> Instances = new List<InstanceData>();
        [DataMember(Order = 13)] public List<RoomData> Rooms = new List<RoomData>();
        [DataMember(Order = 14)] public List<ElementData> Others = new List<ElementData>();
        [DataMember(Order = 15)] public List<ViewData> Views = new List<ViewData>();
        [DataMember(Order = 16)] public List<SheetData> Sheets = new List<SheetData>();
        [DataMember(Order = 17)] public List<ScheduleData> Schedules = new List<ScheduleData>();
        [DataMember(Order = 18)] public List<CountData> NotMigrated = new List<CountData>();
        [DataMember(Order = 19)] public List<LostItem> Lost = new List<LostItem>();
        [DataMember(Order = 20)] public SiteData Site;
        [DataMember(Order = 21)] public List<AnnoData> Annotations = new List<AnnoData>();
        [DataMember(Order = 22)] public List<LevelImage> LevelImages = new List<LevelImage>();
    }

    [DataContract]
    public class LevelImage
    {
        [DataMember(Order = 0)] public string Level;
        [DataMember(Order = 1)] public string View;
        [DataMember(Order = 2)] public string Image;
        [DataMember(Order = 3)] public int Red;      // items that cannot be transferred
        [DataMember(Order = 4)] public int Orange;   // items kept as shapes
    }

    [DataContract]
    public class CountData
    {
        [DataMember(Order = 0)] public string Category;
        [DataMember(Order = 1)] public int Count;
        [DataMember(Order = 2)] public string Reason;
    }

    [DataContract]
    public class ParamData
    {
        [DataMember(Order = 0)] public string Name;
        [DataMember(Order = 1)] public int BuiltIn;            // BuiltInParameter value, 0 if none
        [DataMember(Order = 2)] public string Guid;            // shared parameter GUID, null if none
        [DataMember(Order = 3)] public string Storage;         // String | Double | Integer | ElementId
        [DataMember(Order = 4)] public string S;               // string value
        [DataMember(Order = 5)] public double D;               // double value (internal units)
        [DataMember(Order = 6)] public long I;                 // integer / element id value
        [DataMember(Order = 7)] public string Display;         // AsValueString, for humans / fallback
        [DataMember(Order = 8)] public string DataType;        // ForgeTypeId of the spec, if known
        [DataMember(Order = 9)] public bool ReadOnly;
        [DataMember(Order = 10)] public string RefName;        // name of referenced element (materials, levels...)
    }

    [DataContract]
    public class ElementData
    {
        [DataMember(Order = 0)] public long Id;
        [DataMember(Order = 1)] public string UniqueId;
        [DataMember(Order = 2)] public int CategoryId;
        [DataMember(Order = 3)] public string Category;
        [DataMember(Order = 4)] public string Name;
        [DataMember(Order = 5)] public string Workset;
        [DataMember(Order = 6)] public bool HasGeometry;
        [DataMember(Order = 7)] public List<ParamData> Params = new List<ParamData>();
        [DataMember(Order = 8)] public string Family;
        [DataMember(Order = 9)] public string Type;
        [DataMember(Order = 10)] public string LevelName;
        [DataMember(Order = 11)] public double[] Center;     // bounding box centre, internal units
        [DataMember(Order = 12)] public double[] Size;       // bounding box size
        [DataMember(Order = 13)] public string Image;        // zip entry "images/<id>.png" or null
        [DataMember(Order = 14)] public double Volume;       // solid volume of a native candidate, compared after the rebuild
    }

    /// <summary>Something the package cannot carry (2D items, links, unsupported views...).</summary>
    [DataContract]
    public class LostItem
    {
        [DataMember(Order = 0)] public long Id;
        [DataMember(Order = 1)] public string UniqueId;
        [DataMember(Order = 2)] public string Category;
        [DataMember(Order = 3)] public string Name;
        [DataMember(Order = 4)] public string Family;
        [DataMember(Order = 5)] public string Type;
        [DataMember(Order = 6)] public string View;
        [DataMember(Order = 7)] public string LevelName;
        [DataMember(Order = 8)] public double[] Center;
        [DataMember(Order = 9)] public string Reason;
        [DataMember(Order = 10)] public string Image;
    }

    [DataContract]
    public class CurveData
    {
        [DataMember(Order = 0)] public string Kind;     // Line | Arc
        [DataMember(Order = 1)] public double[] P0;
        [DataMember(Order = 2)] public double[] P1;
        [DataMember(Order = 3)] public double[] Mid;    // a point on the arc (arcs only)
    }

    [DataContract]
    public class MaterialData
    {
        [DataMember(Order = 0)] public string Name;
        [DataMember(Order = 1)] public int[] Color;
        [DataMember(Order = 2)] public int Transparency;
        [DataMember(Order = 3)] public int Shininess;
        [DataMember(Order = 4)] public int Smoothness;
        [DataMember(Order = 5)] public string MaterialClass;
        [DataMember(Order = 6)] public List<ParamData> Params = new List<ParamData>();
    }

    [DataContract]
    public class LevelData : ElementData
    {
        [DataMember(Order = 20)] public double Elevation;
    }

    [DataContract]
    public class GridData : ElementData
    {
        [DataMember(Order = 20)] public CurveData Curve;
    }

    [DataContract]
    public class LayerData
    {
        [DataMember(Order = 0)] public string Function;
        [DataMember(Order = 1)] public double Width;
        [DataMember(Order = 2)] public string Material;
    }

    [DataContract]
    public class HostTypeData
    {
        [DataMember(Order = 0)] public long Id;
        [DataMember(Order = 1)] public string Kind;      // Wall | Floor | Ceiling
        [DataMember(Order = 2)] public string Name;
        [DataMember(Order = 3)] public string WallKind;  // Basic | Curtain | Stacked
        [DataMember(Order = 4)] public List<LayerData> Layers = new List<LayerData>();
        [DataMember(Order = 5)] public int ExteriorShellLayers;
        [DataMember(Order = 6)] public int InteriorShellLayers;
        [DataMember(Order = 7)] public List<ParamData> Params = new List<ParamData>();
    }

    [DataContract]
    public class WallData : ElementData
    {
        [DataMember(Order = 20)] public long TypeId;
        [DataMember(Order = 21)] public long LevelId;
        [DataMember(Order = 22)] public CurveData Curve;
        [DataMember(Order = 23)] public double Height;
        [DataMember(Order = 24)] public double BaseOffset;
        [DataMember(Order = 25)] public long TopLevelId;
        [DataMember(Order = 26)] public double TopOffset;
        [DataMember(Order = 27)] public bool Flipped;
        [DataMember(Order = 28)] public bool Structural;
        [DataMember(Order = 29)] public int LocationLine;
        [DataMember(Order = 30)] public bool NativeOk;   // false -> rebuild as geometry
        [DataMember(Order = 31)] public string Note;
        [DataMember(Order = 32)] public List<CurveData> Profile;      // edited elevation profile, null for a plain wall
        [DataMember(Order = 33)] public List<double[]> Openings;      // rectangular wall openings: x1 y1 z1 x2 y2 z2
        [DataMember(Order = 34)] public double[] Facing;              // exterior direction, used when rebuilding from a profile
        [DataMember(Order = 35)] public double GrossVolume;           // volume without doors, windows and openings; picks the best rebuild
        [DataMember(Order = 36)] public List<CurveData> Sketch;       // edited profile as drawn in Revit, null when never edited
    }

    [DataContract]
    public class SlabData : ElementData
    {
        [DataMember(Order = 20)] public string Kind;     // Floor | Ceiling
        [DataMember(Order = 21)] public long TypeId;
        [DataMember(Order = 22)] public long LevelId;
        [DataMember(Order = 23)] public double Offset;
        [DataMember(Order = 24)] public List<List<CurveData>> Loops = new List<List<CurveData>>();
        [DataMember(Order = 25)] public bool NativeOk;
        [DataMember(Order = 26)] public string Note;
    }

    [DataContract]
    public class InstanceData : ElementData
    {
        [DataMember(Order = 20)] public string FamilyName;
        [DataMember(Order = 21)] public string TypeName;
        [DataMember(Order = 22)] public bool InPlace;
        [DataMember(Order = 23)] public long LevelId;
        [DataMember(Order = 24)] public long HostId;
        [DataMember(Order = 25)] public long SuperComponentId;
        [DataMember(Order = 26)] public double[] Point;
        [DataMember(Order = 27)] public double Rotation;
        [DataMember(Order = 28)] public CurveData Curve;
        [DataMember(Order = 29)] public bool FacingFlipped;
        [DataMember(Order = 30)] public bool HandFlipped;
        [DataMember(Order = 31)] public bool Mirrored;
        [DataMember(Order = 32)] public string StructuralType;
        [DataMember(Order = 33)] public bool NativeOk;
        [DataMember(Order = 34)] public List<ParamData> TypeParams = new List<ParamData>();
        [DataMember(Order = 35)] public double[] Hole;   // hole it cuts in a straight wall: x1 y1 z1 x2 y2 z2
    }

    [DataContract]
    public class RoomData : ElementData
    {
        [DataMember(Order = 20)] public long LevelId;
        [DataMember(Order = 21)] public double[] Point;
        [DataMember(Order = 22)] public string Number;
        [DataMember(Order = 23)] public string RoomName;
    }

    [DataContract]
    public class BoxData
    {
        [DataMember(Order = 0)] public double[] Origin;
        [DataMember(Order = 1)] public double[] BasisX;
        [DataMember(Order = 2)] public double[] BasisY;
        [DataMember(Order = 3)] public double[] BasisZ;
        [DataMember(Order = 4)] public double[] Min;
        [DataMember(Order = 5)] public double[] Max;
    }

    [DataContract]
    public class RangeData
    {
        [DataMember(Order = 0)] public string Plane;     // TopClipPlane, CutPlane, BottomClipPlane, ViewDepthPlane
        [DataMember(Order = 1)] public long LevelId;     // source level id, -1 unlimited/current
        [DataMember(Order = 2)] public string LevelMode; // Level | Unlimited | Current | Above | Below
        [DataMember(Order = 3)] public double Offset;
    }

    [DataContract]
    public class ViewData
    {
        [DataMember(Order = 0)] public long Id;
        [DataMember(Order = 1)] public string Name;
        [DataMember(Order = 2)] public string ViewType;   // FloorPlan, CeilingPlan, EngineeringPlan, ThreeD, Section, Elevation, Detail, DraftingView
        [DataMember(Order = 3)] public long LevelId;
        [DataMember(Order = 4)] public int Scale;
        [DataMember(Order = 5)] public bool CropActive;
        [DataMember(Order = 6)] public bool CropVisible;
        [DataMember(Order = 7)] public BoxData Crop;
        [DataMember(Order = 8)] public List<RangeData> Range = new List<RangeData>();
        [DataMember(Order = 9)] public bool Perspective;
        [DataMember(Order = 10)] public double[] Eye;
        [DataMember(Order = 11)] public double[] Up;
        [DataMember(Order = 12)] public double[] Forward;
        [DataMember(Order = 13)] public bool SectionBoxActive;
        [DataMember(Order = 14)] public BoxData SectionBox;
        [DataMember(Order = 15)] public double[] Origin;
        [DataMember(Order = 16)] public double[] ViewDirection;
        [DataMember(Order = 17)] public List<int> HiddenCategories = new List<int>();
        [DataMember(Order = 18)] public List<ParamData> Params = new List<ParamData>();
        [DataMember(Order = 19)] public string Template;
        [DataMember(Order = 20)] public string SunType;
        [DataMember(Order = 21)] public List<ParamData> SunParams = new List<ParamData>();
        [DataMember(Order = 22)] public string Lighting;      // rendering settings: LightingSource
        [DataMember(Order = 23)] public string ResolutionTarget;
        [DataMember(Order = 24)] public double ResolutionValue;
        [DataMember(Order = 25)] public bool DetailIsSection; // Detail views: true = section callout
        [DataMember(Order = 26)] public int DisplayStyle;
        [DataMember(Order = 27)] public int DetailLevel;
        [DataMember(Order = 28)] public long ParentViewId;    // callouts / elevations: the plan they were made in
    }

    [DataContract]
    public class SiteData
    {
        [DataMember(Order = 0)] public double Latitude;
        [DataMember(Order = 1)] public double Longitude;
        [DataMember(Order = 2)] public double TimeZone;
        [DataMember(Order = 3)] public string PlaceName;
        [DataMember(Order = 4)] public double EastWest;
        [DataMember(Order = 5)] public double NorthSouth;
        [DataMember(Order = 6)] public double Elevation;
        [DataMember(Order = 7)] public double Angle;
        [DataMember(Order = 8)] public string LocationName;
    }

    /// <summary>2D content of a view: text, detail curves, filled regions, tags, detail components.</summary>
    [DataContract]
    public class AnnoData
    {
        [DataMember(Order = 0)] public long Id;
        [DataMember(Order = 1)] public string UniqueId;
        [DataMember(Order = 2)] public string Kind;       // Text | Curve | Region | Tag | RoomTag | Detail
        [DataMember(Order = 3)] public long ViewId;
        [DataMember(Order = 4)] public string Category;
        [DataMember(Order = 5)] public string TypeName;
        [DataMember(Order = 6)] public string FamilyName;
        [DataMember(Order = 7)] public double[] Point;
        [DataMember(Order = 8)] public string Text;
        [DataMember(Order = 9)] public double Width;
        [DataMember(Order = 10)] public double Rotation;
        [DataMember(Order = 11)] public string Align;
        [DataMember(Order = 12)] public CurveData Curve;
        [DataMember(Order = 13)] public string LineStyle;
        [DataMember(Order = 14)] public List<List<CurveData>> Loops = new List<List<CurveData>>();
        [DataMember(Order = 15)] public long TaggedId;
        [DataMember(Order = 16)] public bool Leader;
        [DataMember(Order = 17)] public string Orientation;
        [DataMember(Order = 18)] public double[] LeaderEnd;
        [DataMember(Order = 19)] public bool FacingFlipped;
        [DataMember(Order = 20)] public bool HandFlipped;
        [DataMember(Order = 21)] public List<ParamData> Params = new List<ParamData>();
        [DataMember(Order = 22)] public string ViewName;
        [DataMember(Order = 23)] public string Image;
    }

    [DataContract]
    public class SheetData
    {
        [DataMember(Order = 0)] public long Id;
        [DataMember(Order = 1)] public string Number;
        [DataMember(Order = 2)] public string Name;
        [DataMember(Order = 3)] public string TitleBlockFamily;
        [DataMember(Order = 4)] public string TitleBlockType;
        [DataMember(Order = 5)] public List<ViewportData> Viewports = new List<ViewportData>();
        [DataMember(Order = 6)] public List<ParamData> Params = new List<ParamData>();
    }

    [DataContract]
    public class ViewportData
    {
        [DataMember(Order = 0)] public long ViewId;
        [DataMember(Order = 1)] public double[] Center;
    }

    [DataContract]
    public class ScheduleData
    {
        [DataMember(Order = 0)] public long Id;
        [DataMember(Order = 1)] public string Name;
        [DataMember(Order = 2)] public int CategoryId;
        [DataMember(Order = 3)] public List<string> Fields = new List<string>();
    }

    // ---------- import report (also read by the web tool) ----------

    [DataContract]
    public class ImportReport
    {
        [DataMember(Order = 0)] public string SourceFile;
        [DataMember(Order = 1)] public string SourceRevitVersion;
        [DataMember(Order = 2)] public string TargetRevitVersion;
        [DataMember(Order = 3)] public string ImportedAt;
        [DataMember(Order = 4)] public int Native;
        [DataMember(Order = 5)] public int Geometry;
        [DataMember(Order = 6)] public int Skipped;
        [DataMember(Order = 7)] public int Failed;
        [DataMember(Order = 8)] public int ParamsSet;
        [DataMember(Order = 9)] public int ParamsFailed;
        [DataMember(Order = 10)] public List<ReportItem> Items = new List<ReportItem>();
        [DataMember(Order = 11)] public List<CountData> NotMigrated = new List<CountData>();
        [DataMember(Order = 12)] public List<string> Log = new List<string>();
        [DataMember(Order = 13)] public List<LostItem> Lost = new List<LostItem>();
        [DataMember(Order = 14)] public List<LevelImage> LevelImages = new List<LevelImage>();
    }

    [DataContract]
    public class ReportItem
    {
        [DataMember(Order = 0)] public long SourceId;
        [DataMember(Order = 1)] public string UniqueId;
        [DataMember(Order = 2)] public string Category;
        [DataMember(Order = 3)] public string Name;
        [DataMember(Order = 4)] public string Status;   // native | geometry | skipped | failed
        [DataMember(Order = 5)] public long NewId;
        [DataMember(Order = 6)] public string Note;
        [DataMember(Order = 7)] public string Family;
        [DataMember(Order = 8)] public string Type;
        [DataMember(Order = 9)] public string LevelName;
        [DataMember(Order = 10)] public double[] Center;
        [DataMember(Order = 11)] public string Image;
        [DataMember(Order = 12)] public string View;
    }
}
