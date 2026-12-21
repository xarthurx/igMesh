#nullable enable

using System;
using Grasshopper.Kernel;
using Grasshopper.Kernel.Data;
using Grasshopper.Kernel.Types;
using Gsp;
using Rhino.Geometry;

namespace IgMeshTrial;

// BoundaryLoopsComponent replaces v1 class IGM_BoundLoop, GUID 3a2adc95-6fdb-41cc-8b5b-a611ae4b08e9.
public sealed class BoundaryLoopsComponent : GspComponent {
  public BoundaryLoopsComponent()
      : base("Boundary Loop Points (v2)",
             "igBoundLoop2",
             "compute the boundary loop of the given mesh.",
             "igMesh v2",
             "03::Adjacency+Bound") {
  }

  public override Guid ComponentGuid => new("46be5519-a1b6-4082-9f70-88c05ee3c669");
  public override GH_Exposure Exposure => GH_Exposure.secondary;

  protected override void RegisterInputParams(GH_InputParamManager pManager) {
    pManager.AddMeshParameter("Mesh", "M", "Input mesh for analysis.", GH_ParamAccess.item);
  }

  protected override void RegisterOutputParams(GH_OutputParamManager pManager) {
    pManager.AddIntegerParameter("Boundary Index",
                                 "B",
                                 "the boundary vertex indices of the input mesh",
                                 GH_ParamAccess.tree);
    pManager.AddPointParameter(
        "Boundary Point", "P", "the boundary vertex points of the input mesh", GH_ParamAccess.tree);
  }

  protected override void Solve(IGH_DataAccess da) {
    Mesh mesh = new();
    if (!da.GetData(0, ref mesh)) return;

    NativeApi.BoundaryLoopsResult result = NativeApi.BoundaryLoops(mesh);
    var indexTree = new GH_Structure<GH_Integer>();
    var pointTree = new GH_Structure<GH_Point>();
    for (int loop = 0; loop < result.Loops.Length; loop++) {
      GH_Path path = new(loop);
      indexTree.EnsurePath(path);
      pointTree.EnsurePath(path);
      foreach (int vertex in result.Loops[loop]) {
        indexTree.Append(new GH_Integer(vertex), path);
        pointTree.Append(new GH_Point(mesh.Vertices.Point3dAt(vertex)), path);
      }
    }

    da.SetDataTree(0, indexTree);
    da.SetDataTree(1, pointTree);
  }
}

// BoundaryEdgesComponent replaces v1 class IGM_BoundEdge, GUID f4983646-592d-475a-bce2-f57767095810.
public sealed class BoundaryEdgesComponent : GspComponent {
  public BoundaryEdgesComponent()
      : base("Boundary Edge (v2)",
             "igBoundEdge2",
             "compute the boundary edges the given mesh.",
             "igMesh v2",
             "03::Adjacency+Bound") {
  }

  public override Guid ComponentGuid => new("8ece2238-ec9e-4e0e-b1fb-1f73c07b8c4f");
  public override GH_Exposure Exposure => GH_Exposure.secondary;

  protected override void RegisterInputParams(GH_InputParamManager pManager) {
    pManager.AddMeshParameter("Mesh", "M", "Input mesh for analysis.", GH_ParamAccess.item);
  }

  protected override void RegisterOutputParams(GH_OutputParamManager pManager) {
    pManager.AddLineParameter("Boundary edges.", "E", "the boundary edges.", GH_ParamAccess.list);
    pManager.AddIntegerParameter("Vertex Indices of the boundary edges.",
                                 "EV",
                                 "the vertex indices of the boundary edges.",
                                 GH_ParamAccess.tree);
    pManager.AddIntegerParameter("Boundary Triangle indices.",
                                 "T",
                                 "the indices of the boundary triangles.",
                                 GH_ParamAccess.list);
  }

  protected override void Solve(IGH_DataAccess da) {
    Mesh mesh = new();
    if (!da.GetData(0, ref mesh)) return;

    NativeApi.BoundaryEdgesResult result = NativeApi.BoundaryEdges(mesh);
    int edgeCount = result.Face.Length;
    var lines = new Line[edgeCount];
    var vertexTree = new GH_Structure<GH_Integer>();
    for (int edge = 0; edge < edgeCount; edge++) {
      int start = result.Edges[2 * edge];
      int end = result.Edges[2 * edge + 1];
      GH_Path path = new(edge);
      vertexTree.EnsurePath(path);
      vertexTree.Append(new GH_Integer(start), path);
      vertexTree.Append(new GH_Integer(end), path);
      lines[edge] = new Line(mesh.Vertices.Point3dAt(start), mesh.Vertices.Point3dAt(end));
    }

    da.SetDataList(0, lines);
    da.SetDataTree(1, vertexTree);
    da.SetDataList(2, result.Face);
  }
}
