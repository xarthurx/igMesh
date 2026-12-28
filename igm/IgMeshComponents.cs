#nullable enable

using System;
using System.Collections.Generic;
using Grasshopper.Kernel;
using Grasshopper.Kernel.Data;
using Grasshopper.Kernel.Types;
using Gsp;
using Rhino.Geometry;

namespace igm;

public sealed class IGM_heat_geodesic_dist : GspComponent {
  public IGM_heat_geodesic_dist()
      : base("HeatGeo Distance",
             "igGeoDist",
             "Compute geodesic distance of multiple sources on a mesh using the " +
                 "heat-transfer-inspired fast approximation method.",
             "igMesh",
             "06::measure") {
  }

  public override Guid ComponentGuid => new Guid("449dc8bc-4b60-412e-aa5e-9fea06532c6d");
  public override GH_Exposure Exposure => GH_Exposure.quarternary;
  protected override System.Drawing.Bitmap Icon => Properties.Resources.meshHeatGeodesic;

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

public sealed class IGM_quad_planarity : GspComponent {
  public IGM_quad_planarity()
      : base("Quad Mesh Planarity",
             "igQuadPlanarity",
             "Compute the planarity of the quad faces in a quad mesh.",
             "igMesh",
             "09::Utils") {
  }

  public override Guid ComponentGuid => new Guid("cc0fea73-0311-4a62-a383-a9423a0b314c");
  public override GH_Exposure Exposure => GH_Exposure.quarternary;
  protected override System.Drawing.Bitmap Icon => Properties.Resources.meshPlanarity;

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

public sealed class IGM_quad_planarize : GspComponent {
  public IGM_quad_planarize()
      : base("Quad Mesh Planarize",
             "igQuadPlanarize",
             "Planarize the quad faces in a quad mesh.",
             "igMesh",
             "09::Utils") {
  }

  public override Guid ComponentGuid => new Guid("923f1d6e-e4b0-46e2-b913-e78545bfd7ab");
  public override GH_Exposure Exposure => GH_Exposure.quarternary;
  protected override System.Drawing.Bitmap Icon => Properties.Resources.meshPlanarize;

  protected override void RegisterInputParams(GH_InputParamManager pManager) {
    pManager.AddMeshParameter("Mesh", "M", "Input mesh for analysis.", GH_ParamAccess.item);
    pManager.AddIntegerParameter(
        "Iter", "I", "Max iteration for planarization.", GH_ParamAccess.item, 100);
    pManager.AddNumberParameter(
        "Thres", "T", "Threshold to stop the planarization.", GH_ParamAccess.item, 0.005);
    pManager[1].Optional = true;
    pManager[2].Optional = true;
  }

  protected override void RegisterOutputParams(GH_OutputParamManager pManager) {
    pManager.AddMeshParameter("Mesh", "M", "The planarized quad mesh.", GH_ParamAccess.item);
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

public sealed class IGM_principal_curvature : GspComponent {
  public IGM_principal_curvature()
      : base("Principal Curvature",
             "igCurvaturePrincipal",
             "Compute the principal curvature directions and magnitude of the given triangle mesh.",
             "igMesh",
             "06::measure") {
  }

  public override Guid ComponentGuid => new Guid("ab67cd8c-b15b-40b4-b052-e8d39ccc1ea5");
  public override GH_Exposure Exposure => GH_Exposure.secondary;
  protected override System.Drawing.Bitmap Icon => Properties.Resources.meshCurvaturePrincipal;

  protected override void RegisterInputParams(GH_InputParamManager pManager) {
    pManager.AddMeshParameter("Mesh", "M", "Input mesh for analysis.", GH_ParamAccess.item);
    pManager.AddIntegerParameter(
        "radius",
        "r",
        "Size of the neighbourhood: the number of edge steps from the vertex. A value below 2 counts as 2. A larger neighbourhood increases the error where the surface is strongly curved.",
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
      : base("Random Points",
             "igRndPt",
             "Randomly sample N points on surface of the given mesh, Brep, or planar closed curve.",
             "igMesh",
             "09::Utils") {
  }

  public override Guid ComponentGuid => new Guid("65ca4a98-4af8-4fb3-9c01-92465dbffed8");
  public override GH_Exposure Exposure => GH_Exposure.secondary;
  protected override System.Drawing.Bitmap Icon => Properties.Resources.meshRandomPtsOnMesh;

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
    if (mesh is null) {
      AddRuntimeMessage(
          GH_RuntimeMessageLevel.Error, "Failed to convert the input geometry to a mesh.");
      return;
    }
    if (SamplingMeshConverter.InvalidMeshWarning(mesh) is string invalidMesh) {
      AddRuntimeMessage(GH_RuntimeMessageLevel.Warning, invalidMesh);
    }
    _ = da.GetData(1, ref count);
    _ = da.GetData(2, ref seed);

    NativeApi.RandomPointsResult result = NativeApi.RandomPoints(mesh, count, seed);
    da.SetDataList(0, result.P);
    da.SetDataList(1, TriangleFaceIndexMapping.ToInputFaceIndices(mesh, result.Face));
    if (MeshComponentRemarks.TryGetTriangleSplitRemark(mesh, out string remark)) {
      AddRuntimeMessage(GH_RuntimeMessageLevel.Remark, remark);
    }
  }
}

public sealed class BlueNoisePointsComponent : GspComponent {
  public BlueNoisePointsComponent()
      : base("Blue Noise Points",
             "igBlueNoisePt",
             "Sample blue noise points on the surface of the input geometry.",
             "igMesh",
             "09::Utils") {
  }

  public override Guid ComponentGuid => new Guid("0d71c8f6-4895-4be3-93a4-99744e41ae4c");
  public override GH_Exposure Exposure => GH_Exposure.secondary;
  protected override System.Drawing.Bitmap Icon => Properties.Resources.meshBlueNoisePtsOnMesh;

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
    if (mesh is null) {
      AddRuntimeMessage(
          GH_RuntimeMessageLevel.Error, "Failed to convert the input geometry to a mesh.");
      return;
    }
    if (SamplingMeshConverter.InvalidMeshWarning(mesh) is string invalidMesh) {
      AddRuntimeMessage(GH_RuntimeMessageLevel.Warning, invalidMesh);
    }
    _ = da.GetData(1, ref count);
    _ = da.GetData(2, ref seed);

    NativeApi.BlueNoisePointsResult result = NativeApi.BlueNoisePoints(mesh, count, seed);
    da.SetDataList(0, result.P);
    da.SetDataList(1, TriangleFaceIndexMapping.ToInputFaceIndices(mesh, result.Face));
    if (MeshComponentRemarks.TryGetTriangleSplitRemark(mesh, out string remark)) {
      AddRuntimeMessage(GH_RuntimeMessageLevel.Remark, remark);
    }
  }
}

public sealed class IGM_vert_vert_adjacency : GspComponent {
  public IGM_vert_vert_adjacency()
      : base("Vertex-Vertex Adjacency",
             "iAdjVV",
             "Compute the vertex-vertex adjacency relationship of the given mesh.",
             "igMesh",
             "03::Adjacency+Bound") {
  }

  public override Guid ComponentGuid => new Guid("911ef079-7033-43b6-ad57-1d385c5b8406");
  public override GH_Exposure Exposure => GH_Exposure.primary;
  protected override System.Drawing.Bitmap Icon => Properties.Resources.meshAdjacencyVertVert;

  protected override void RegisterInputParams(GH_InputParamManager pManager) {
    pManager.AddMeshParameter("Mesh", "M", "Input mesh for analysis.", GH_ParamAccess.item);
  }

  protected override void RegisterOutputParams(GH_OutputParamManager pManager) {
    pManager.AddIntegerParameter(
        "Adjacency Indices", "VV", "the adjacency list of the input mesh", GH_ParamAccess.tree);
    pManager.AddPointParameter(
        "Adjacency Vertices", "P", "the adjacency vertices of the input mesh", GH_ParamAccess.tree);
  }

  protected override void Solve(IGH_DataAccess da) {
    Mesh mesh = new Mesh();
    if (!da.GetData(0, ref mesh)) return;

    int[][] adjacency = NativeApi.VertexAdjacency(mesh).Adjacency;
    Point3d[] vertices = mesh.Vertices.ToPoint3dArray();
    var indexTree = new GH_Structure<GH_Integer>();
    var pointTree = new GH_Structure<GH_Point>();
    for (int vertex = 0; vertex < adjacency.Length; vertex++) {
      GH_Path path = new GH_Path(vertex);
      indexTree.EnsurePath(path);
      pointTree.EnsurePath(path);
      foreach (int neighbor in adjacency[vertex]) {
        indexTree.Append(new GH_Integer(neighbor), path);
        pointTree.Append(new GH_Point(vertices[neighbor]), path);
      }
    }
    da.SetDataTree(0, indexTree);
    da.SetDataTree(1, pointTree);
  }
}

internal static class SamplingMeshConverter {
  // Returns a warning for a mesh that Rhino finds invalid, and null for a valid mesh. The
  // components do not reject such a mesh: the native function uses the faces that have area
  // and gives a warning for the other faces. The text has the first line of Rhino's reason.
  internal static string? InvalidMeshWarning(Mesh mesh) {
    if (mesh.IsValidWithLog(out string log)) return null;

    string reason = string.Empty;
    foreach (string line in (log ?? string.Empty).Split('\n')) {
      reason = string.Join(" ", line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
      if (reason.Length > 0) break;
    }
    if (reason.Length > 200) reason = reason.Substring(0, 200);
    const string use = "The component samples the faces that have area.";
    return reason.Length == 0
        ? "Rhino finds the mesh not valid. " + use
        : $"Rhino finds the mesh not valid ({reason}). {use}";
  }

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
            var boundaryPoints = new Point3d[parameters.Length];
            for (int i = 0; i < parameters.Length; i++) {
              boundaryPoints[i] = curve.PointAt(parameters[i]);
            }

            Point3d centroid = Point3d.Origin;
            foreach (Point3d point in boundaryPoints) centroid += point;
            centroid /= boundaryPoints.Length;
            var vertices = new Point3d[parameters.Length + 1];
            Array.Copy(boundaryPoints, vertices, boundaryPoints.Length);
            vertices[^1] = centroid;
            curveMesh.Vertices.AddVertices(vertices);
            int center = vertices.Length - 1;
            var faces = new MeshFace[parameters.Length];
            for (int i = 0; i < parameters.Length - 1; i++) {
              faces[i] = new MeshFace(center, i, i + 1);
            }
            faces[^1] = new MeshFace(center, parameters.Length - 1, 0);
            curveMesh.Faces.AddFaces(faces);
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
    combined.Append(meshes);
    return combined;
  }
}
