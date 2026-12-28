#nullable enable

using System;
using System.Collections.Generic;
using Grasshopper.Kernel;
using Grasshopper.Kernel.Data;
using Grasshopper.Kernel.Types;
using Gsp;
using Rhino.Geometry;

namespace igm;

// Replaces v1 class igm.IGM_meshClosestPtNorm (GUID f6f25007-3035-423c-b21f-bb4976333f91).
public sealed class IGM_meshClosestPtNorm : GH_Component {
  public IGM_meshClosestPtNorm()
      : base("Mesh Closest Point Normal",
             "igClosestPtNorm",
             "Get the normal vector on the mesh from the closest point of a given point.",
             "igMesh",
             "09::Utils") {
  }

  public override Guid ComponentGuid => new("f6f25007-3035-423c-b21f-bb4976333f91");
  public override GH_Exposure Exposure => GH_Exposure.primary;
  protected override System.Drawing.Bitmap Icon => Properties.Resources.meshClosestPtNorm;

  protected override void RegisterInputParams(GH_InputParamManager pManager) {
    pManager.AddMeshParameter("Mesh", "M", "Base mesh for calculation.", GH_ParamAccess.item);
    pManager.AddPointParameter("Point", "P", "Point to calculate from.", GH_ParamAccess.item);
  }

  protected override void RegisterOutputParams(GH_OutputParamManager pManager) {
    pManager.AddPointParameter("Closest Point", "CP", "Closest point on the mesh.", GH_ParamAccess.item);
    pManager.AddVectorParameter("Normal", "N", "Normal vector at the closest point.", GH_ParamAccess.item);
  }

  protected override void SolveInstance(IGH_DataAccess da) {
    var mesh = new Mesh();
    Point3d point = Point3d.Unset;
    if (!da.GetData(0, ref mesh) || !da.GetData(1, ref point)) return;

    Mesh target = mesh;
    if (InvalidMeshes.Warning(mesh, "The component uses the faces that have area.")
        is string invalidMesh) {
      AddRuntimeMessage(GH_RuntimeMessageLevel.Warning, invalidMesh);
      if (InvalidMeshes.HasIndexOutsideMesh(mesh)) {
        AddRuntimeMessage(GH_RuntimeMessageLevel.Error, InvalidMeshes.IndexOutsideMesh);
        return;
      }
      // In the copy, Rhino removes each face without area, and it makes a triangle from a
      // quad that has a repeated corner. The vertices and their normals do not change.
      target = mesh.DuplicateMesh();
      target.Faces.CullDegenerateFaces();
      if (target.Faces.Count == 0) {
        AddRuntimeMessage(GH_RuntimeMessageLevel.Error, InvalidMeshes.NoFaceWithArea);
        return;
      }
    }
    if (!point.IsValid) return;

    MeshPoint? closest = target.ClosestMeshPoint(point, 0.0);
    if (closest is null) {
      AddRuntimeMessage(
          GH_RuntimeMessageLevel.Error, "Rhino found no closest point on the mesh.");
      return;
    }
    Vector3d normal = target.NormalAt(closest);
    da.SetData(0, closest.Point);
    da.SetData(1, normal);
  }
}

// Replaces v1 class igm.IGM_isoline_scalar (GUID e70efc9e-e42f-453d-bcdf-e73dbdddbf70).
public sealed class IGM_isoline_scalar : GspComponent {
  public IGM_isoline_scalar()
      : base("Isoline",
             "igIsoline",
             "Extract the isolines of a given mesh from its scalar field.",
             "igMesh",
             "09::Utils") {
  }

  public override Guid ComponentGuid => new("e70efc9e-e42f-453d-bcdf-e73dbdddbf70");
  public override GH_Exposure Exposure => GH_Exposure.primary;
  protected override System.Drawing.Bitmap Icon => Properties.Resources.meshIsoline;

  protected override void RegisterInputParams(GH_InputParamManager pManager) {
    pManager.AddMeshParameter("Mesh", "M", "Input mesh for analysis.", GH_ParamAccess.item);
    pManager.AddNumberParameter(
        "Mesh Scalar", "S", "Scalar values for the vertices.", GH_ParamAccess.list);
    pManager.AddNumberParameter(
        "Isoline t",
        "t",
        "Isoline parameters in [0, 1]. 0 is the minimum and 1 the maximum of the scalar field.",
        GH_ParamAccess.list);
  }

  protected override void RegisterOutputParams(GH_OutputParamManager pManager) {
    pManager.AddPointParameter(
        "Isoline Point",
        "P",
        "Isoline points, one branch {t index; polyline index} per connected piece, ordered " +
            "along the curve. Closed isolines repeat their first point at the end.",
        GH_ParamAccess.tree);
  }

  protected override void Solve(IGH_DataAccess da) {
    var mesh = new Mesh();
    var scalar = new List<double>();
    var relativeLevels = new List<double>();
    if (!da.GetData(0, ref mesh) || !da.GetDataList(1, scalar) ||
        !da.GetDataList(2, relativeLevels)) return;

    if (scalar.Count != mesh.Vertices.Count) {
      AddRuntimeMessage(
          GH_RuntimeMessageLevel.Error,
          $"Got {scalar.Count} scalar values for {mesh.Vertices.Count} mesh vertices; each vertex needs exactly one value.");
      return;
    }

    double scalarMin = double.PositiveInfinity;
    double scalarMax = double.NegativeInfinity;
    foreach (double value in scalar) {
      if (!double.IsFinite(value)) {
        AddRuntimeMessage(
            GH_RuntimeMessageLevel.Error,
            "The scalar field contains a value that is not finite.");
        return;
      }
      scalarMin = Math.Min(scalarMin, value);
      scalarMax = Math.Max(scalarMax, value);
    }

    if (scalarMax <= scalarMin) {
      AddRuntimeMessage(
          GH_RuntimeMessageLevel.Warning,
          "The scalar field is constant, so it has no isolines.");
      return;
    }

    var isoValues = new double[relativeLevels.Count];
    for (int i = 0; i < relativeLevels.Count; i++) {
      double t = relativeLevels[i];
      if (t < 0.0 || t > 1.0) {
        AddRuntimeMessage(
            GH_RuntimeMessageLevel.Warning,
            "parameter t should be in the range [0, 1].");
      }
      isoValues[i] = scalarMin + t * (scalarMax - scalarMin);
    }

    NativeApi.IsolinesResult result =
        NativeApi.Isolines(mesh, scalar.ToArray(), isoValues);
    var points = new GH_Structure<GH_Point>();
    for (int iso = 0; iso < isoValues.Length; iso++) {
      bool foundPolyline = false;
      int localPolyline = 0;
      for (int polyline = 0; polyline < result.PolylineIso.Length; polyline++) {
        if (result.PolylineIso[polyline] != iso) continue;
        foundPolyline = true;
        GH_Path path = new(iso, localPolyline++);
        for (int pointIndex = 0; pointIndex < result.P.Length; pointIndex++) {
          if (result.Polyline[pointIndex] == polyline &&
              result.IsoIndex[pointIndex] == iso) {
            points.Append(new GH_Point(result.P[pointIndex]), path);
          }
        }
      }
      if (!foundPolyline) {
        points.EnsurePath(new GH_Path(iso, 0));
        AddRuntimeMessage(
            GH_RuntimeMessageLevel.Warning,
            $"No isoline at t = {relativeLevels[iso]}; the scalar field never crosses it.");
      }
    }

    da.SetDataTree(0, points);
  }
}

// Replaces v1 class igm.IGM_planeDisplay (GUID 6a3ca764-4429-4240-82b5-9dd1634b7b1c).
public sealed class IGM_planeDisplay : GH_Component {
  private readonly List<Line> lines = new();
  private readonly List<int> widths = new();
  private readonly List<System.Drawing.Color> colors = new();

  public IGM_planeDisplay()
      : base("Plane Coordinate Display",
             "igPlaneDisp",
             "Display a plane by its 3 coordinate axes with colors (X=Pink, Y=Green, Z=Blue).",
             "igMesh",
             "09::Utils") {
  }

  public override Guid ComponentGuid => new("6a3ca764-4429-4240-82b5-9dd1634b7b1c");
  public override GH_Exposure Exposure => GH_Exposure.primary;
  protected override System.Drawing.Bitmap Icon => Properties.Resources.planeDisplay;

  protected override void RegisterInputParams(GH_InputParamManager pManager) {
    pManager.AddPlaneParameter("Plane", "P", "Plane to display.", GH_ParamAccess.item);
    pManager.AddNumberParameter("Scale", "S", "Scale of the axes.", GH_ParamAccess.item, 1.0);
  }

  protected override void RegisterOutputParams(GH_OutputParamManager pManager) {
  }

  protected override void BeforeSolveInstance() {
    lines.Clear();
    widths.Clear();
    colors.Clear();
  }

  protected override void SolveInstance(IGH_DataAccess da) {
    Plane plane = Plane.Unset;
    double scale = double.NaN;
    if (!da.GetData(0, ref plane) || !da.GetData(1, ref scale)) return;
    if (!plane.IsValid || !Rhino.RhinoMath.IsValidDouble(scale)) return;

    Line x = new(plane.Origin, plane.XAxis * scale);
    Line y = new(plane.Origin, plane.YAxis * scale);
    Line z = new(plane.Origin, plane.ZAxis * scale);
    lines.Add(x);
    lines.Add(y);
    lines.Add(z);
    widths.Add(Math.Min(10, (int)(x.Length * 0.1) + 1));
    widths.Add(Math.Min(10, (int)(y.Length * 0.1) + 1));
    widths.Add(Math.Min(10, (int)(z.Length * 0.1) + 1));
    colors.Add(System.Drawing.Color.DeepPink);
    colors.Add(System.Drawing.Color.LightGreen);
    colors.Add(System.Drawing.Color.DeepSkyBlue);
  }

  public override void DrawViewportWires(IGH_PreviewArgs args) {
    base.DrawViewportWires(args);
    for (int i = 0; i < lines.Count; i++) {
      args.Display.DrawLine(lines[i], colors[i], widths[i]);
      args.Display.DrawArrowHead(
          lines[i].To, lines[i].Direction, colors[i], 0, lines[i].Length * 0.2);
    }
  }
}
