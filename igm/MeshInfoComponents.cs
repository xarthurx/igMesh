#nullable enable

using System;
using Grasshopper.Kernel;
using Grasshopper.Kernel.Data;
using Grasshopper.Kernel.Types;
using Gsp;
using System.IO;
using Rhino.Geometry;

namespace igm;

// MeshInfoComponent replaces v1 class IGM_mesh_info, GUID 80bb92aa-6cc4-4cd0-bfa8-a841ecbb9da8.
public sealed class IGM_mesh_info : GspComponent {
  public IGM_mesh_info()
      : base("Mesh Info",
             "igMeshInfo",
             "Provide various mesh info: V, F, centroid, volume.",
             "igMesh",
             "01::Info+IO") {
  }

  public override Guid ComponentGuid => new("80bb92aa-6cc4-4cd0-bfa8-a841ecbb9da8");
  public override GH_Exposure Exposure => GH_Exposure.secondary;
  protected override System.Drawing.Bitmap Icon => Properties.Resources.meshInfo;

  protected override void RegisterInputParams(GH_InputParamManager pManager) {
    pManager.AddMeshParameter("Mesh", "M", "Input mesh for analysis.", GH_ParamAccess.item);
  }

  protected override void RegisterOutputParams(GH_OutputParamManager pManager) {
    pManager.AddPointParameter(
        "Vertex", "V", "The vertices of the input mesh.", GH_ParamAccess.list);
    pManager.AddIntegerParameter(
        "Face", "F", "The face of the input mesh as three indices into V.", GH_ParamAccess.tree);
    pManager.AddPointParameter("Centroid",
                               "cen",
                               "The centroid using surface integral if the input mesh is closed.",
                               GH_ParamAccess.item);
    pManager.AddNumberParameter("Volume",
                                "vol",
                                "The volume of the mesh if the input mesh is closed.",
                                GH_ParamAccess.item);
  }

  protected override void Solve(IGH_DataAccess da) {
    Mesh mesh = new();
    if (!da.GetData(0, ref mesh)) return;

    NativeApi.CentroidResult result = NativeApi.Centroid(mesh);
    var faceTree = new GH_Structure<GH_Integer>();
    int[] faces = mesh.Faces.ToIntArray(false);
    int faceCount = mesh.Faces.Count;
    for (int i = 0; i < faceCount; i++) {
      int offset = 4 * i;
      GH_Path path = new(i);
      faceTree.EnsurePath(path);
      faceTree.Append(new GH_Integer(faces[offset]), path);
      faceTree.Append(new GH_Integer(faces[offset + 1]), path);
      faceTree.Append(new GH_Integer(faces[offset + 2]), path);
      if (faces[offset + 3] != faces[offset + 2]) {
        faceTree.Append(new GH_Integer(faces[offset + 3]), path);
      }
    }

    da.SetDataList(0, mesh.Vertices.ToPoint3dArray());
    da.SetDataTree(1, faceTree);
    da.SetData(2, result.Center);
    da.SetData(3, result.Volume);
  }
}

// LibraryInfoComponent replaces v1 class igmInfoExporter, GUID 97a612f9-3fb9-4eb4-a4ed-ec988ac8dab6.
public sealed class igmInfoExporter : GspComponent {
  public igmInfoExporter()
      : base("igMesh Library Info",
             "igLibInfo",
             "Check IGM version and whether everything is loaded correctly on all platforms.",
             "igMesh",
             "00::info") {
  }

  public override Guid ComponentGuid => new("97a612f9-3fb9-4eb4-a4ed-ec988ac8dab6");
  public override GH_Exposure Exposure => GH_Exposure.primary;
  protected override System.Drawing.Bitmap Icon => Properties.Resources.pluginIcon;

  protected override void RegisterInputParams(GH_InputParamManager pManager) {
  }

  protected override void RegisterOutputParams(GH_OutputParamManager pManager) {
    pManager.AddTextParameter(
        "Info", "info", "Plugin info for loading native lib.", GH_ParamAccess.item);
  }

  protected override void Solve(IGH_DataAccess da) {
    string path = Native.LibraryPath;
    string library = Path.GetFileName(path);
    string coreVersion = Native.CoreVersion();
    string pluginVersion = new igmInfo().Version;
    da.SetData(0,
               $"Native library loaded successfully from: {path}\n" +
                   $"Library name: {library}\n" +
                   $"Core version: {coreVersion}\n" +
                   $"Plugin version: {pluginVersion}");
  }
}
