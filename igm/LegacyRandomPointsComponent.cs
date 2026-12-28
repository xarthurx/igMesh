#nullable enable

using System;
using System.Windows.Forms;
using Grasshopper.Kernel;
using Gsp;
using Rhino.Geometry;

namespace igm;

public sealed class IGM_random_points : GspComponent {
  private string mode = "random";

  public IGM_random_points()
      : base("Random Points",
             "igRndPt",
             "Randomly sample N points on the surface of the given mesh, Brep, or planar " +
                 "closed curve with random or uniform distribution.",
             "igMesh",
             "09::Utils") {
  }

  public override Guid ComponentGuid => new("5819dc11-ccff-41eb-b126-96c34911ddc1");
  public override GH_Exposure Exposure => GH_Exposure.hidden;
  public override bool Obsolete => true;
  protected override System.Drawing.Bitmap Icon => Properties.Resources.meshRandomPtsOnMesh;

  protected override void RegisterInputParams(GH_InputParamManager pManager) {
    pManager.AddGeometryParameter(
        "Geometry",
        "G",
        "Input geometry for analysis: mesh, Brep, NURBS surface, or planar closed curve.",
        GH_ParamAccess.item);
    pManager.AddIntegerParameter(
        "Number", "N", "Number of sampled points.", GH_ParamAccess.item, 100);
    pManager[1].Optional = true;
  }

  protected override void RegisterOutputParams(GH_OutputParamManager pManager) {
    pManager.AddPointParameter("Sampled Points", "P", "The N sampled points.", GH_ParamAccess.list);
    pManager.AddIntegerParameter(
        "Face Index", "FI", "The corresponding face indices of the sampled points.", GH_ParamAccess.list);
  }

  protected override void Solve(IGH_DataAccess da) {
    GeometryBase? geometry = null;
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

    int count = 100;
    if (!da.GetData(1, ref count) || count == 0) return;

    if (mode == "random") {
      NativeApi.RandomPointsResult result = NativeApi.RandomPoints(mesh, count, 0);
      da.SetDataList(0, result.P);
      da.SetDataList(1, TriangleFaceIndexMapping.ToInputFaceIndices(mesh, result.Face));
    } else {
      NativeApi.BlueNoisePointsResult result = NativeApi.BlueNoisePoints(mesh, count, 0);
      da.SetDataList(0, result.P);
      da.SetDataList(1, TriangleFaceIndexMapping.ToInputFaceIndices(mesh, result.Face));
    }
    if (MeshComponentRemarks.TryGetTriangleSplitRemark(mesh, out string remark)) {
      AddRuntimeMessage(GH_RuntimeMessageLevel.Remark, remark);
    }
  }

  protected override void BeforeSolveInstance() {
    Message = mode.ToUpperInvariant();
  }

  public override void AppendAdditionalMenuItems(ToolStripDropDown menu) {
    base.AppendAdditionalMenuItems(menu);
    Menu_AppendSeparator(menu);
    Menu_AppendItem(menu, "Mode:", (_, _) => { }, false).Font = GH_FontServer.StandardItalic;
    Menu_AppendItem(menu, " Random", (_, _) => SelectMode("random"), true, mode == "random");
    Menu_AppendItem(menu, " Uniform", (_, _) => SelectMode("uniform"), true, mode == "uniform");
  }

  private void SelectMode(string value) {
    mode = value;
    Message = mode.ToUpperInvariant();
    ExpireSolution(true);
  }

  public override bool Write(GH_IO.Serialization.GH_IWriter writer) {
    writer.SetString("mode", mode);
    return base.Write(writer);
  }

  public override bool Read(GH_IO.Serialization.GH_IReader reader) {
    mode = reader.ItemExists("mode") ? reader.GetString("mode") : "random";
    Message = mode.ToUpperInvariant();
    return base.Read(reader);
  }
}
