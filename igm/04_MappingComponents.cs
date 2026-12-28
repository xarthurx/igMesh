#nullable enable

using System;
using System.Collections.Generic;
using Grasshopper.Kernel;
using Rhino.Geometry;
using Gsp;

namespace igm;

// Replaces v1 class igm.IGM_mapColorFace (GUID ff648905-f144-4d2e-b443-d51bc7b83258).
public sealed class IGM_mapColorFace : GH_Component {
  private Mesh renderMesh = new();

  public IGM_mapColorFace()
      : base("Mesh Colours ~ Face",
             "igMeshColourFace",
             "Map a list of face color to mesh faces.",
             "igMesh",
             "04::Mapping") {
  }

  public override Guid ComponentGuid => new("ff648905-f144-4d2e-b443-d51bc7b83258");
  public override GH_Exposure Exposure => GH_Exposure.secondary;
  protected override System.Drawing.Bitmap Icon => Properties.Resources.meshColourFace;

  protected override void RegisterInputParams(GH_InputParamManager pManager) {
    pManager.AddMeshParameter("Mesh", "M", "Base mesh.", GH_ParamAccess.item);
    pManager.AddColourParameter("Color", "FC", "Face color.", GH_ParamAccess.list);
  }

  protected override void RegisterOutputParams(GH_OutputParamManager pManager) {
  }

  protected override void SolveInstance(IGH_DataAccess da) {
    var mesh = new Mesh();
    if (!da.GetData(0, ref mesh)) return;

    int faceCount = mesh.Faces.Count;
    // For a mesh that Rhino finds invalid: the faces that Rhino finds without area. The
    // component does not draw them.
    bool[]? withoutArea = null;
    int drawnCount = faceCount;
    if (InvalidMeshes.Warning(mesh, "The component colours the faces that have area.")
        is string invalidMesh) {
      AddRuntimeMessage(GH_RuntimeMessageLevel.Warning, invalidMesh);
      if (InvalidMeshes.HasIndexOutsideMesh(mesh)) {
        AddRuntimeMessage(GH_RuntimeMessageLevel.Error, InvalidMeshes.IndexOutsideMesh);
        return;
      }
      mesh.Faces.GetZeroAreaFaces(out int[] whollyDegenerate, out _);
      withoutArea = new bool[faceCount];
      foreach (int face in whollyDegenerate) {
        if (!withoutArea[face]) {
          withoutArea[face] = true;
          drawnCount--;
        }
      }
      if (drawnCount == 0) {
        AddRuntimeMessage(GH_RuntimeMessageLevel.Error, InvalidMeshes.NoFaceWithArea);
        return;
      }
    }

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
    var renderVertices = new Point3d[drawnCount * 4];
    var renderColors = new System.Drawing.Color[drawnCount * 4];
    var renderFaces = new MeshFace[drawnCount];
    int drawn = 0;
    for (int i = 0; i < faceCount; i++) {
      if (withoutArea is not null && withoutArea[i]) continue;
      int source = 4 * i;
      int offset = 4 * drawn;
      renderVertices[offset] = vertices[faceIndices[source]];
      renderVertices[offset + 1] = vertices[faceIndices[source + 1]];
      renderVertices[offset + 2] = vertices[faceIndices[source + 2]];
      renderVertices[offset + 3] = vertices[faceIndices[source + 3]];
      renderColors[offset] = faceColors[i];
      renderColors[offset + 1] = faceColors[i];
      renderColors[offset + 2] = faceColors[i];
      renderColors[offset + 3] = faceColors[i];
      renderFaces[drawn] = new MeshFace(offset, offset + 1, offset + 2, offset + 3);
      drawn++;
    }

    renderMesh.Vertices.AddVertices(renderVertices);
    renderMesh.VertexColors.SetColors(renderColors);
    renderMesh.Faces.AddFaces(renderFaces);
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
public sealed class IGM_remap_VtoF : GspComponent {
  public IGM_remap_VtoF()
      : base("Remap Vertices To Faces",
             "igRemapVF",
             "Move a scalar field defined on vertices to faces by averaging.",
             "igMesh",
             "04::Mapping") {
  }

  public override Guid ComponentGuid => new("b2743097-03cb-4897-968f-bdcc3e0f95fc");
  public override GH_Exposure Exposure => GH_Exposure.primary;
  protected override System.Drawing.Bitmap Icon => Properties.Resources.scalarRemapVtoF;

  protected override void RegisterInputParams(GH_InputParamManager pManager) {
    pManager.AddMeshParameter("Mesh", "M", "Base mesh.", GH_ParamAccess.item);
    pManager.AddNumberParameter("Scalar", "S", "Scalar defined on vertices.", GH_ParamAccess.list);
  }

  protected override void RegisterOutputParams(GH_OutputParamManager pManager) {
    pManager.AddNumberParameter(
        "Remapped Scalar", "SF", "The remapped values on faces.", GH_ParamAccess.list);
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
public sealed class IGM_remap_FtoV : GspComponent {
  public IGM_remap_FtoV()
      : base("Remap Faces To Vertices",
             "igRemapFV",
             "Move a scalar field defined on faces to vertices by averaging.",
             "igMesh",
             "04::Mapping") {
  }

  public override Guid ComponentGuid => new("a0ee589c-082d-4ca1-bdfe-f5e3a3ddd6c8");
  public override GH_Exposure Exposure => GH_Exposure.primary;
  protected override System.Drawing.Bitmap Icon => Properties.Resources.scalarRemapFtoV;

  protected override void RegisterInputParams(GH_InputParamManager pManager) {
    pManager.AddMeshParameter("Mesh", "M", "Base mesh.", GH_ParamAccess.item);
    pManager.AddNumberParameter("Scalar", "S", "Scalar defined on faces.", GH_ParamAccess.list);
  }

  protected override void RegisterOutputParams(GH_OutputParamManager pManager) {
    pManager.AddNumberParameter(
        "Remapped Scalar", "SV", "The remapped values on vertices.", GH_ParamAccess.list);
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
