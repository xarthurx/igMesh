#nullable enable

using System;
using System.Collections.Generic;
using Grasshopper.Kernel;
using Grasshopper.Kernel.Data;
using Grasshopper.Kernel.Types;
using Gsp;
using Rhino.Geometry;

namespace IgMeshTrial;

public sealed class HeatGeodesicComponent : GspComponent {
  public HeatGeodesicComponent()
      : base("HeatGeo Distance (v2)",
             "igGeoDist2",
             "Compute geodesic distance of multiple sources on a mesh using the " +
                 "heat-transfer-inspired fast approximation method.",
             "igMesh v2",
             "06::measure") {
  }

  public override Guid ComponentGuid => new Guid("5ea38a21-c92e-480c-a88d-503e2142afa2");
  public override GH_Exposure Exposure => GH_Exposure.quarternary;

  protected override void RegisterInputParams(GH_InputParamManager pManager) {
    pManager.AddMeshParameter("Mesh", "M", "Input mesh for analysis.", GH_ParamAccess.item);
    pManager.AddIntegerParameter(
        "Source", "S", "Source vertex list to compute distance from.", GH_ParamAccess.list);
    pManager.AddBooleanParameter(
        "Re-compute",
        "B",
        "Recompute the whole process. v2 ignores this input because the native cache keys on mesh data.",
        GH_ParamAccess.item,
        false);
  }

  protected override void RegisterOutputParams(GH_OutputParamManager pManager) {
    pManager.AddNumberParameter(
        "Distance", "D", "The computed distance list of each vertex.", GH_ParamAccess.list);
  }

  protected override void Solve(IGH_DataAccess da) {
    Mesh mesh = new Mesh();
    var sources = new List<int>();
    bool ignoredRecompute = false;
    if (!da.GetData(0, ref mesh)) return;
    _ = da.GetDataList(1, sources);
    _ = da.GetData(2, ref ignoredRecompute);

    NativeApi.HeatGeodesicResult result = NativeApi.HeatGeodesic(mesh, sources.ToArray());
    da.SetDataList(0, result.D);
  }
}

public sealed class QuadPlanarityComponent : GspComponent {
  public QuadPlanarityComponent()
      : base("Quad Mesh Planarity (v2)",
             "igQuadPlanarity2",
             "Compute the planarity of the quad faces in a quad mesh.",
             "igMesh v2",
             "09::Utils") {
  }

  public override Guid ComponentGuid => new Guid("87d3a304-001d-4c47-b964-5892cd9a51de");
  public override GH_Exposure Exposure => GH_Exposure.quarternary;

  protected override void RegisterInputParams(GH_InputParamManager pManager) {
    pManager.AddMeshParameter("Mesh", "M", "Input mesh for analysis.", GH_ParamAccess.item);
  }

  protected override void RegisterOutputParams(GH_OutputParamManager pManager) {
    pManager.AddNumberParameter(
        "Face Planarity", "FP", "The planarity of the quad faces.", GH_ParamAccess.list);
  }

  protected override void Solve(IGH_DataAccess da) {
    Mesh mesh = new Mesh();
    if (!da.GetData(0, ref mesh)) return;

    NativeApi.QuadPlanarityResult result = NativeApi.QuadPlanarity(mesh);
    da.SetDataList(0, result.Planarity);
  }
}

public sealed class PlanarizeQuadsComponent : GspComponent {
  public PlanarizeQuadsComponent()
      : base("Quad Mesh Planarize (v2)",
             "igQuadPlanarize2",
             "Planarize the quad faces in a quad mesh.",
             "igMesh v2",
             "09::Utils") {
  }

  public override Guid ComponentGuid => new Guid("b5397a34-559b-4e13-b1cf-1e2354b039ce");
  public override GH_Exposure Exposure => GH_Exposure.quarternary;

  protected override void RegisterInputParams(GH_InputParamManager pManager) {
    pManager.AddMeshParameter("Mesh", "M", "Input mesh for analysis.", GH_ParamAccess.item);
    pManager.AddIntegerParameter(
        "Iter", "I", "Max iteration for planarization.", GH_ParamAccess.item, 100);
    pManager.AddNumberParameter(
        "Thres", "T", "Threshould to stop the planarization.", GH_ParamAccess.item, 0.005);
    pManager[1].Optional = true;
    pManager[2].Optional = true;
  }

  protected override void RegisterOutputParams(GH_OutputParamManager pManager) {
    pManager.AddMeshParameter("Mesh", "M", "THe planarized quad mesh.", GH_ParamAccess.item);
  }

  protected override void Solve(IGH_DataAccess da) {
    Mesh mesh = new Mesh();
    int maxIterations = 100;
    double threshold = 0.005;
    if (!da.GetData(0, ref mesh)) return;
    _ = da.GetData(1, ref maxIterations);
    _ = da.GetData(2, ref threshold);

    NativeApi.PlanarizeQuadsResult result =
        NativeApi.PlanarizeQuads(mesh, maxIterations, threshold);
    da.SetData(0, result.Mesh);
  }
}

public sealed class PrincipalCurvatureComponent : GspComponent {
  public PrincipalCurvatureComponent()
      : base("Principal Curvature (v2)",
             "igCurvaturePrincipal2",
             "Compute the principal curvature directions and magnitude of the given triangle mesh.",
             "igMesh v2",
             "06::measure") {
  }

  public override Guid ComponentGuid => new Guid("6da48b20-4355-4564-9e51-efe1d18e123e");
  public override GH_Exposure Exposure => GH_Exposure.secondary;

  protected override void RegisterInputParams(GH_InputParamManager pManager) {
    pManager.AddMeshParameter("Mesh", "M", "Input mesh for analysis.", GH_ParamAccess.item);
    pManager.AddIntegerParameter(
        "radius",
        "r",
        "controls the size of the neighbourhood used, 1 = average edge length.",
        GH_ParamAccess.item,
        5);
    pManager[1].Optional = true;
  }

  protected override void RegisterOutputParams(GH_OutputParamManager pManager) {
    pManager.AddVectorParameter("Principal Dir 1",
                                "PD1",
                                "Maximal curvature direction for each vertex.",
                                GH_ParamAccess.list);
    pManager.AddVectorParameter("Principal Dir 2",
                                "PD2",
                                "Minimal curvature direction for each vertex.",
                                GH_ParamAccess.list);
    pManager.AddNumberParameter("Principal Value 1",
                                "PV1",
                                "Maximal curvature value for each vertex.",
                                GH_ParamAccess.list);
    pManager.AddNumberParameter("Principal Value 2",
                                "PV2",
                                "Minimal curvature value for each vertex.",
                                GH_ParamAccess.list);
  }

  protected override void Solve(IGH_DataAccess da) {
    Mesh mesh = new Mesh();
    int radius = 5;
    if (!da.GetData(0, ref mesh)) return;
    _ = da.GetData(1, ref radius);

    NativeApi.PrincipalCurvatureResult result = NativeApi.PrincipalCurvature(mesh, radius);
    da.SetDataList(0, result.PD1);
    da.SetDataList(1, result.PD2);
    da.SetDataList(2, result.PV1);
    da.SetDataList(3, result.PV2);
  }
}

public sealed class RandomPointsComponent : GspComponent {
  public RandomPointsComponent()
      : base("Random Points (v2)",
             "igRndPt2",
             "Randomly sample N points on surface of the given mesh, Brep, or planar closed curve.",
             "igMesh v2",
             "09::Utils") {
  }

  public override Guid ComponentGuid => new Guid("65ca4a98-4af8-4fb3-9c01-92465dbffed8");
  public override GH_Exposure Exposure => GH_Exposure.secondary;

  protected override void RegisterInputParams(GH_InputParamManager pManager) {
    pManager.AddGeometryParameter(
        "Geometry",
        "G",
        "Input geometry for analysis: mesh, Brep, NURBS surface, or planar closed curve.",
        GH_ParamAccess.item);
    pManager.AddIntegerParameter(
        "Number", "N", "Number of sampled points.", GH_ParamAccess.item, 100);
    pManager.AddIntegerParameter(
        "Seed", "S", "Seed for the random generator.", GH_ParamAccess.item, 0);
    pManager[1].Optional = true;
    pManager[2].Optional = true;
  }

  protected override void RegisterOutputParams(GH_OutputParamManager pManager) {
    pManager.AddPointParameter("Sampled Points", "P", "The N sampled points.", GH_ParamAccess.list);
    pManager.AddIntegerParameter("Face Index",
                                 "FI",
                                 "The corresponding face indices of the sampled points.",
                                 GH_ParamAccess.list);
  }

  protected override void Solve(IGH_DataAccess da) {
    GeometryBase? geometry = null;
    int count = 100;
    int seed = 0;
    if (!da.GetData(0, ref geometry) || geometry is null) return;
    Mesh? mesh = SamplingMeshConverter.Convert(geometry);
    if (mesh is null || !mesh.IsValid) {
      AddRuntimeMessage(
          GH_RuntimeMessageLevel.Error,
          "Failed to convert input geometry to mesh or resulting mesh is invalid.");
      return;
    }
    _ = da.GetData(1, ref count);
    _ = da.GetData(2, ref seed);

    NativeApi.RandomPointsResult result = NativeApi.RandomPoints(mesh, count, seed);
    da.SetDataList(0, result.P);
    da.SetDataList(1, result.Face);
  }
}

public sealed class BlueNoisePointsComponent : GspComponent {
  public BlueNoisePointsComponent()
      : base("Blue Noise Points (v2)",
             "igBlueNoise2",
             "Sample blue noise points on the surface of the input geometry.",
             "igMesh v2",
             "09::Utils") {
  }

  public override Guid ComponentGuid => new Guid("0d71c8f6-4895-4be3-93a4-99744e41ae4c");
  public override GH_Exposure Exposure => GH_Exposure.secondary;

  protected override void RegisterInputParams(GH_InputParamManager pManager) {
    pManager.AddGeometryParameter(
        "Geometry",
        "G",
        "Input geometry for analysis: mesh, Brep, NURBS surface, or planar closed curve.",
        GH_ParamAccess.item);
    pManager.AddIntegerParameter(
        "Number", "N", "Number of sampled points.", GH_ParamAccess.item, 100);
    pManager.AddIntegerParameter(
        "Seed", "S", "Seed for the random generator.", GH_ParamAccess.item, 0);
    pManager[1].Optional = true;
    pManager[2].Optional = true;
  }

  protected override void RegisterOutputParams(GH_OutputParamManager pManager) {
    pManager.AddPointParameter("Sampled Points", "P", "The N sampled points.", GH_ParamAccess.list);
    pManager.AddIntegerParameter("Face Index",
                                 "FI",
                                 "The corresponding face indices of the sampled points.",
                                 GH_ParamAccess.list);
  }

  protected override void Solve(IGH_DataAccess da) {
    GeometryBase? geometry = null;
    int count = 100;
    int seed = 0;
    if (!da.GetData(0, ref geometry) || geometry is null) return;
    Mesh? mesh = SamplingMeshConverter.Convert(geometry);
    if (mesh is null || !mesh.IsValid) {
      AddRuntimeMessage(
          GH_RuntimeMessageLevel.Error,
          "Failed to convert input geometry to mesh or resulting mesh is invalid.");
      return;
    }
    _ = da.GetData(1, ref count);
    _ = da.GetData(2, ref seed);

    NativeApi.BlueNoisePointsResult result = NativeApi.BlueNoisePoints(mesh, count, seed);
    da.SetDataList(0, result.P);
    da.SetDataList(1, result.Face);
  }
}

public sealed class VertexAdjacencyComponent : GspComponent {
  public VertexAdjacencyComponent()
      : base("Vertex-Vertex Adjacency (v2)",
             "iAdjVV2",
             "Compute the vertex-vertex adjacency relationship of the given mesh.",
             "igMesh v2",
             "03::Adjacency+Bound") {
  }

  public override Guid ComponentGuid => new Guid("d9348dcd-363d-4522-89de-20bb2a065901");
  public override GH_Exposure Exposure => GH_Exposure.primary;

  protected override void RegisterInputParams(GH_InputParamManager pManager) {
    pManager.AddMeshParameter("Mesh", "M", "Input mesh for analysis.", GH_ParamAccess.item);
  }

  protected override void RegisterOutputParams(GH_OutputParamManager pManager) {
    pManager.AddIntegerParameter(
        "Adjacency Idices", "VV", "the adjacency list of the input mesh", GH_ParamAccess.tree);
    pManager.AddPointParameter(
        "Adjacency Vertices", "P", "the adjacency vertices of the input mesh", GH_ParamAccess.tree);
  }

  protected override void Solve(IGH_DataAccess da) {
    Mesh mesh = new Mesh();
    if (!da.GetData(0, ref mesh)) return;

    int[][] adjacency = NativeApi.VertexAdjacency(mesh).Adjacency;
    var indexTree = new GH_Structure<GH_Integer>();
    var pointTree = new GH_Structure<GH_Point>();
    for (int vertex = 0; vertex < adjacency.Length; vertex++) {
      GH_Path path = new GH_Path(vertex);
      indexTree.EnsurePath(path);
      pointTree.EnsurePath(path);
      foreach (int neighbor in adjacency[vertex]) {
        indexTree.Append(new GH_Integer(neighbor), path);
        pointTree.Append(new GH_Point(mesh.Vertices.Point3dAt(neighbor)), path);
      }
    }
    da.SetDataTree(0, indexTree);
    da.SetDataTree(1, pointTree);
  }
}

internal static class SamplingMeshConverter {
  internal static Mesh? Convert(GeometryBase geometry) {
    switch (geometry) {
      case Mesh mesh:
        return mesh;
      case Brep brep:
        return ConvertBrep(brep);
      case Surface surface:
        Brep? surfaceBrep = surface.ToBrep();
        return surfaceBrep is null ? null : ConvertBrep(surfaceBrep);
      case Curve curve when curve.IsClosed && curve.IsPlanar():
        if (curve.TryGetPlane(out Plane plane)) {
          if (curve.TryGetPolyline(out Polyline polyline)) {
            return Mesh.CreateFromClosedPolyline(polyline);
          }

          double[]? parameters = curve.DivideByCount(50, true);
          if (parameters is not null && parameters.Length > 3) {
            var curveMesh = new Mesh();
            for (int i = 0; i < parameters.Length; i++) {
              curveMesh.Vertices.Add(curve.PointAt(parameters[i]));
            }

            Point3d centroid = Point3d.Origin;
            for (int i = 0; i < curveMesh.Vertices.Count; i++) {
              centroid += curveMesh.Vertices.Point3dAt(i);
            }
            centroid /= curveMesh.Vertices.Count;
            curveMesh.Vertices.Add(centroid);
            int center = curveMesh.Vertices.Count - 1;
            for (int i = 0; i < parameters.Length - 1; i++) {
              curveMesh.Faces.AddFace(center, i, i + 1);
            }
            curveMesh.Faces.AddFace(center, parameters.Length - 1, 0);
            return curveMesh.IsValid ? curveMesh : null;
          }
        }
        break;
    }

    return null;
  }

  private static Mesh? ConvertBrep(Brep brep) {
    MeshingParameters parameters = MeshingParameters.Default;
    parameters.RelativeTolerance = 0.1;
    parameters.MinimumEdgeLength = 0.01;
    Mesh[]? meshes = Mesh.CreateFromBrep(brep, parameters);
    if (meshes is null || meshes.Length == 0) return null;

    var combined = new Mesh();
    foreach (Mesh part in meshes) combined.Append(part);
    return combined;
  }
}
