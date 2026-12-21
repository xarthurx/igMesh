#nullable enable

using System;
using Grasshopper.Kernel;
using Grasshopper.Kernel.Data;
using Grasshopper.Kernel.Types;
using Gsp;
using Rhino.Geometry;

namespace igm;

// VertexNormalComponent replaces v1 class IGM_normals_vert, GUID 51a9a99e-207d-4cb7-b49d-f89bab1b446a.
public sealed class IGM_normals_vert : GspComponent {
  public IGM_normals_vert()
      : base("Vertex Normal",
             "igNormals_V",
             "Compute per-vertex normals of the given mesh.",
             "igMesh",
             "02::Properties") {
  }

  public override Guid ComponentGuid => new("51a9a99e-207d-4cb7-b49d-f89bab1b446a");
  public override GH_Exposure Exposure => GH_Exposure.secondary;
  protected override System.Drawing.Bitmap Icon => Properties.Resources.meshNormalVertex;

  protected override void RegisterInputParams(GH_InputParamManager pManager) {
    pManager.AddMeshParameter("Mesh", "M", "Input mesh for analysis.", GH_ParamAccess.item);
  }

  protected override void RegisterOutputParams(GH_OutputParamManager pManager) {
    pManager.AddVectorParameter("Vertex Normals",
                                "VN",
                                "the per-vertex normals of the input mesh's faces",
                                GH_ParamAccess.list);
  }

  protected override void Solve(IGH_DataAccess da) {
    Mesh mesh = new();
    if (!da.GetData(0, ref mesh)) return;

    NativeApi.VertexNormalsResult result = NativeApi.VertexNormals(mesh);
    da.SetDataList(0, result.Normals);
  }
}

// FaceNormalComponent replaces v1 class IGM_normals_face, GUID 3b03e8b2-ffd3-4679-b94e-3582f485a877.
public sealed class IGM_normals_face : GspComponent {
  public IGM_normals_face()
      : base("Face Normal",
             "igNormals_F",
             "Compute per-face normals of the given mesh.",
             "igMesh",
             "02::Properties") {
  }

  public override Guid ComponentGuid => new("3b03e8b2-ffd3-4679-b94e-3582f485a877");
  public override GH_Exposure Exposure => GH_Exposure.secondary;
  protected override System.Drawing.Bitmap Icon => Properties.Resources.meshNormalFace;

  protected override void RegisterInputParams(GH_InputParamManager pManager) {
    pManager.AddMeshParameter("Mesh", "M", "Input mesh for analysis.", GH_ParamAccess.item);
  }

  protected override void RegisterOutputParams(GH_OutputParamManager pManager) {
    pManager.AddVectorParameter("Face Normals",
                                "FN",
                                "the per-face normals of the input mesh's faces",
                                GH_ParamAccess.list);
  }

  protected override void Solve(IGH_DataAccess da) {
    Mesh mesh = new();
    if (!da.GetData(0, ref mesh)) return;

    NativeApi.FaceNormalsResult result = NativeApi.FaceNormals(mesh);
    da.SetDataList(0, result.Normals);
  }
}

// EdgeNormalComponent replaces v1 class IGL_normals_edge, GUID 362d6e4a-81ce-4613-8e71-62019f8aff3d.
public sealed class IGL_normals_edge : GspComponent {
  public IGL_normals_edge()
      : base("Edge Normal",
             "iNormals_E",
             "Compute per-edge normals for a triangle mesh by weighted face normals based on " +
                 "different weighting schemes.",
             "igMesh",
             "02::Properties") {
  }

  public override Guid ComponentGuid => new("362d6e4a-81ce-4613-8e71-62019f8aff3d");
  public override GH_Exposure Exposure => GH_Exposure.secondary;
  protected override System.Drawing.Bitmap Icon => Properties.Resources.meshNormalEdge;

  protected override void RegisterInputParams(GH_InputParamManager pManager) {
    pManager.AddMeshParameter("Mesh", "M", "Input mesh to analysis.", GH_ParamAccess.item);
    pManager.AddIntegerParameter(
        "Weighting Type",
        "w",
        "The weighting type how face normals influence edge normals: 0-uniform; 1-area average.",
        GH_ParamAccess.item,
        1);
    pManager[1].Optional = true;
  }

  protected override void RegisterOutputParams(GH_OutputParamManager pManager) {
    pManager.AddVectorParameter(
        "Edge Normal", "EN", "The per edge normals of the input mesh.", GH_ParamAccess.list);
    pManager.AddIntegerParameter("Edge End Index into Vertex List",
                                 "EI",
                                 "Each edge runs from the smaller vertex index to the larger vertex index.",
                                 GH_ParamAccess.tree);
    pManager.AddIntegerParameter("Edge Index",
                                 "EMAP",
                                 "The edge opposite corner c of face f is at item c * face count + f.",
                                 GH_ParamAccess.list);
  }

  protected override void Solve(IGH_DataAccess da) {
    Mesh mesh = new();
    int weighting = 1;
    if (!da.GetData(0, ref mesh)) return;
    _ = da.GetData(1, ref weighting);

    NativeApi.EdgeNormalsResult result = NativeApi.EdgeNormals(mesh, weighting);
    var edgeTree = new GH_Structure<GH_Integer>();
    int edgeCount = result.Edges.Length / 2;
    for (int i = 0; i < edgeCount; i++) {
      GH_Path path = new(i);
      edgeTree.EnsurePath(path);
      edgeTree.Append(new GH_Integer(result.Edges[2 * i]), path);
      edgeTree.Append(new GH_Integer(result.Edges[2 * i + 1]), path);
    }

    if (MeshComponentRemarks.TryGetTriangleSplitRemark(mesh, out string remark)) {
      AddRuntimeMessage(GH_RuntimeMessageLevel.Remark, remark);
    }
    da.SetDataList(0, result.EdgeNormals);
    da.SetDataTree(1, edgeTree);
    da.SetDataList(2, EdgeMapLayout.ToV1Order(result.EdgeMap));
  }
}

// CornerNormalComponent replaces v1 class IGM_normals_corner, GUID a393245d-7c44-4437-b808-8c375e5e6ec4.
public sealed class IGM_normals_corner : GspComponent {
  public IGM_normals_corner()
      : base("Corner Normal",
             "igNormals_C",
             "Compute per-corner normals for a triangle mesh by computing the area-weighted " +
                 "average of normals at incident faces whose normals deviate  less than the " +
                 "provided " + "threshold.",
             "igMesh",
             "02::Properties") {
  }

  public override Guid ComponentGuid => new("a393245d-7c44-4437-b808-8c375e5e6ec4");
  public override GH_Exposure Exposure => GH_Exposure.secondary;
  protected override System.Drawing.Bitmap Icon => Properties.Resources.meshNormalCorner;

  protected override void RegisterInputParams(GH_InputParamManager pManager) {
    pManager.AddMeshParameter("Mesh", "M", "Input mesh for analysis.", GH_ParamAccess.item);
    pManager.AddNumberParameter("Degree Threshold",
                                "t",
                                "A threshold in degrees on sharp angles.",
                                GH_ParamAccess.item,
                                10.0);
    pManager[1].Optional = true;
  }

  protected override void RegisterOutputParams(GH_OutputParamManager pManager) {
    pManager.AddVectorParameter("Corner Normals",
                                "CN",
                                "The per-corner normals of the input mesh's faces.",
                                GH_ParamAccess.tree);
  }

  protected override void Solve(IGH_DataAccess da) {
    Mesh mesh = new();
    double threshold = 10.0;
    if (!da.GetData(0, ref mesh)) return;
    _ = da.GetData(1, ref threshold);

    NativeApi.CornerNormalsResult result = NativeApi.CornerNormals(mesh, threshold);
    var cornerTree = new GH_Structure<GH_Vector>();
    for (int i = 0; i < result.Corner0.Length; i++) {
      GH_Path path = new(i);
      cornerTree.EnsurePath(path);
      cornerTree.Append(new GH_Vector(result.Corner0[i]), path);
      cornerTree.Append(new GH_Vector(result.Corner1[i]), path);
      cornerTree.Append(new GH_Vector(result.Corner2[i]), path);
    }

    if (MeshComponentRemarks.TryGetTriangleSplitRemark(mesh, out string remark)) {
      AddRuntimeMessage(GH_RuntimeMessageLevel.Remark, remark);
    }
    da.SetDataTree(0, cornerTree);
  }
}
