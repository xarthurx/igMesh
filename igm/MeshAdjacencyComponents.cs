#nullable enable

using System;
using Grasshopper.Kernel;
using Grasshopper.Kernel.Data;
using Grasshopper.Kernel.Types;
using Gsp;
using Rhino.Geometry;

namespace igm;

// VertexTriangleAdjacencyComponent replaces v1 class IGM_vert_tri_adjacency, GUID 32c63b12-c43f-40fb-913c-9df607e43305.
public sealed class IGM_vert_tri_adjacency : GspComponent {
  public IGM_vert_tri_adjacency()
      : base("Vertex-Triangle Adjacency",
             "igAdjVT",
             "Compute the vertex-triangle adjacency relationship of the given mesh.",
             "igMesh",
             "03::Adjacency+Bound") {
  }

  public override Guid ComponentGuid => new("32c63b12-c43f-40fb-913c-9df607e43305");
  public override GH_Exposure Exposure => GH_Exposure.primary;
  protected override System.Drawing.Bitmap Icon => Properties.Resources.meshAdjacencyVertTri;

  protected override void RegisterInputParams(GH_InputParamManager pManager) {
    pManager.AddMeshParameter("Mesh", "M", "Input mesh for analysis.", GH_ParamAccess.item);
  }

  protected override void RegisterOutputParams(GH_OutputParamManager pManager) {
    pManager.AddIntegerParameter(
        "Adjacency V-T",
        "VT",
        "indices of the adjacent triangles to the corresponding vertex.",
        GH_ParamAccess.tree);
    pManager.AddIntegerParameter("Adjacency V-T",
                                 "VTI",
                                 "index of incidence within incident faces listed in VF.",
                                 GH_ParamAccess.tree);
  }

  protected override void Solve(IGH_DataAccess da) {
    Mesh mesh = new();
    if (!da.GetData(0, ref mesh)) return;

    NativeApi.VertexTriangleAdjacencyResult result = NativeApi.VertexTriangleAdjacency(mesh);
    var faceTree = new GH_Structure<GH_Integer>();
    var cornerTree = new GH_Structure<GH_Integer>();
    for (int i = 0; i < result.Face.Length; i++) {
      GH_Path path = new(i);
      faceTree.EnsurePath(path);
      cornerTree.EnsurePath(path);
      foreach (int triangle in result.Face[i]) faceTree.Append(new GH_Integer(triangle), path);
      foreach (int corner in result.Corner[i]) cornerTree.Append(new GH_Integer(corner), path);
    }

    if (MeshComponentRemarks.TryGetTriangleSplitRemark(mesh, out string remark)) {
      AddRuntimeMessage(GH_RuntimeMessageLevel.Remark, remark);
    }
    da.SetDataTree(0, faceTree);
    da.SetDataTree(1, cornerTree);
  }
}

// TriangleAdjacencyComponent replaces v1 class IGM_tri_tri_adjacency, GUID f2947234-060d-44de-bd8f-f9601b0e780f.
public sealed class IGM_tri_tri_adjacency : GspComponent {
  public IGM_tri_tri_adjacency()
      : base("Triangle-Triangle Adjacency",
             "igAdjTT",
             "Compute the triangle-triangle adjacency relationship of the given mesh.",
             "igMesh",
             "03::Adjacency+Bound") {
  }

  public override Guid ComponentGuid => new("f2947234-060d-44de-bd8f-f9601b0e780f");
  public override GH_Exposure Exposure => GH_Exposure.primary;
  protected override System.Drawing.Bitmap Icon => Properties.Resources.meshAdjacencyTriTri;

  protected override void RegisterInputParams(GH_InputParamManager pManager) {
    pManager.AddMeshParameter("Mesh", "M", "Input mesh for analysis.", GH_ParamAccess.item);
  }

  protected override void RegisterOutputParams(GH_OutputParamManager pManager) {
    pManager.AddIntegerParameter(
        "Adjacency T-T index",
        "TT",
        "The item {{i}}(j) is the id of the triangle adjacent to the j edge of triangle i.",
        GH_ParamAccess.tree);
    pManager.AddIntegerParameter("Adjacency T-T edge index",
                                 "TTI",
                                 "The item{{i}}(j) is the id of edge of the triangle TT(i,j) " +
                                     "that is adjacent with triangle i.",
                                 GH_ParamAccess.tree);
  }

  protected override void Solve(IGH_DataAccess da) {
    Mesh mesh = new();
    if (!da.GetData(0, ref mesh)) return;

    NativeApi.TriangleAdjacencyResult result = NativeApi.TriangleAdjacency(mesh);
    var adjacencyTree = new GH_Structure<GH_Integer>();
    var edgeTree = new GH_Structure<GH_Integer>();
    int triangleCount = result.TT.Length / 3;
    for (int triangle = 0; triangle < triangleCount; triangle++) {
      GH_Path path = new(triangle);
      adjacencyTree.EnsurePath(path);
      edgeTree.EnsurePath(path);
      for (int localEdge = 0; localEdge < 3; localEdge++) {
        int index = triangle * 3 + localEdge;
        adjacencyTree.Append(new GH_Integer(result.TT[index]), path);
        edgeTree.Append(new GH_Integer(result.TTI[index]), path);
      }
    }

    if (MeshComponentRemarks.TryGetTriangleSplitRemark(mesh, out string remark)) {
      AddRuntimeMessage(GH_RuntimeMessageLevel.Remark, remark);
    }
    da.SetDataTree(0, adjacencyTree);
    da.SetDataTree(1, edgeTree);
  }
}
