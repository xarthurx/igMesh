#nullable enable

using System;
using System.Collections.Generic;
using Grasshopper.Kernel;
using Rhino.Geometry;
using Gsp;

namespace IgMeshTrial;

// Replaces v1 class igm.IGM_mapColorFace (GUID ff648905-f144-4d2e-b443-d51bc7b83258).
public sealed class MeshColoursFaceComponent : GH_Component {
  private Mesh renderMesh = new();

  public MeshColoursFaceComponent()
      : base("Mesh Colours ~ Face (v2)",
             "igMeshColourFace2",
             "Map a list of face color to mesh faces.",
             "igMesh v2",
             "04::Mapping") {
  }

  public override Guid ComponentGuid => new("bdce065b-8a26-4597-8f8c-bbb4649eb07b");
  public override GH_Exposure Exposure => GH_Exposure.secondary;

  protected override void RegisterInputParams(GH_InputParamManager pManager) {
    pManager.AddMeshParameter("Mesh", "M", "Base mesh.", GH_ParamAccess.item);
    pManager.AddColourParameter("Color", "FC", "Face color.", GH_ParamAccess.list);
  }

  protected override void RegisterOutputParams(GH_OutputParamManager pManager) {
  }

  protected override void SolveInstance(IGH_DataAccess da) {
    var mesh = new Mesh();
    if (!da.GetData(0, ref mesh)) return;
    if (!mesh.IsValid) {
      AddRuntimeMessage(GH_RuntimeMessageLevel.Warning, "Invalid Mesh.");
      return;
    }

    int faceCount = mesh.Faces.Count;
    int[] faceIndices = mesh.Faces.ToIntArray(false);
    Point3d[] vertices = mesh.Vertices.ToPoint3dArray();
    var faceColors = new List<System.Drawing.Color>();
    if (!da.GetDataList(1, faceColors)) return;

    if (faceColors.Count != faceCount) {
      AddRuntimeMessage(GH_RuntimeMessageLevel.Error,
                        "Face number and color number does not match.");
      return;
    }

    renderMesh = new Mesh();
    for (int i = 0; i < faceCount; i++) {
      int offset = 4 * i;
      renderMesh.Vertices.Add(vertices[faceIndices[offset]]);
      renderMesh.Vertices.Add(vertices[faceIndices[offset + 1]]);
      renderMesh.Vertices.Add(vertices[faceIndices[offset + 2]]);
      renderMesh.Vertices.Add(vertices[faceIndices[offset + 3]]);
      renderMesh.VertexColors.Add(faceColors[i]);
      renderMesh.VertexColors.Add(faceColors[i]);
      renderMesh.VertexColors.Add(faceColors[i]);
      renderMesh.VertexColors.Add(faceColors[i]);
      renderMesh.Faces.AddFace(i * 4, i * 4 + 1, i * 4 + 2, i * 4 + 3);
    }

    renderMesh.Normals.ComputeNormals();
    renderMesh.Compact();
  }

  public override void DrawViewportMeshes(IGH_PreviewArgs args) {
    args.Display.DrawMeshShaded(
        renderMesh, new Rhino.Display.DisplayMaterial(System.Drawing.Color.Black));
    base.DrawViewportMeshes(args);
  }
}

// Replaces v1 class igm.IGM_remap_VtoF (GUID b2743097-03cb-4897-968f-bdcc3e0f95fc).
public sealed class VertexToFaceValuesComponent : GspComponent {
  public VertexToFaceValuesComponent()
      : base("Remap Vertices To Faces (v2)",
             "igRemapVF2",
             "Move a scalar field defined on vertices to faces by averaging.",
             "igMesh v2",
             "04::Mapping") {
  }

  public override Guid ComponentGuid => new("9543d9f7-da9d-401d-b686-0b6ac429b57e");
  public override GH_Exposure Exposure => GH_Exposure.primary;

  protected override void RegisterInputParams(GH_InputParamManager pManager) {
    pManager.AddMeshParameter("Mesh", "M", "Base mesh.", GH_ParamAccess.item);
    pManager.AddNumberParameter("Scalar", "S", "Scalar defined on vertices.", GH_ParamAccess.list);
  }

  protected override void RegisterOutputParams(GH_OutputParamManager pManager) {
    pManager.AddNumberParameter(
        "Remaped Scalar", "SF", "The remapped values on faces.", GH_ParamAccess.list);
  }

  protected override void Solve(IGH_DataAccess da) {
    var mesh = new Mesh();
    var scalar = new List<double>();
    if (!da.GetData(0, ref mesh) || !da.GetDataList(1, scalar)) return;

    NativeApi.VertexToFaceValuesResult result =
        NativeApi.VertexToFaceValues(mesh, scalar.ToArray());
    da.SetDataList(0, result.FaceValues);
  }
}

// Replaces v1 class igm.IGM_remap_FtoV (GUID a0ee589c-082d-4ca1-bdfe-f5e3a3ddd6c8).
public sealed class FaceToVertexValuesComponent : GspComponent {
  public FaceToVertexValuesComponent()
      : base("Remap Faces To Vertices (v2)",
             "igRemapFV2",
             "Move a scalar field defined on faces to vertices by averaging.",
             "igMesh v2",
             "04::Mapping") {
  }

  public override Guid ComponentGuid => new("d86203cb-b870-4b53-822c-0379d0c0ab3f");
  public override GH_Exposure Exposure => GH_Exposure.primary;

  protected override void RegisterInputParams(GH_InputParamManager pManager) {
    pManager.AddMeshParameter("Mesh", "M", "Base mesh.", GH_ParamAccess.item);
    pManager.AddNumberParameter("Scalar", "S", "Scalar defined on faces.", GH_ParamAccess.list);
  }

  protected override void RegisterOutputParams(GH_OutputParamManager pManager) {
    pManager.AddNumberParameter(
        "Remaped Scalar", "SV", "The remapped valuse on vertices.", GH_ParamAccess.list);
  }

  protected override void Solve(IGH_DataAccess da) {
    var mesh = new Mesh();
    var scalar = new List<double>();
    if (!da.GetData(0, ref mesh) || !da.GetDataList(1, scalar)) return;

    NativeApi.FaceToVertexValuesResult result =
        NativeApi.FaceToVertexValues(mesh, scalar.ToArray());
    da.SetDataList(0, result.VertexValues);
  }
}
