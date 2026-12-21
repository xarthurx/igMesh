#nullable enable

using System;
using Grasshopper.Kernel;
using Gsp;
using Rhino.Geometry;

namespace igm;

// Replaces v1 class igm.IGM_paramHarmonic (GUID bc1ad1ab-be4f-4b3e-9beb-b15729db8b53).
public sealed class IGM_paramHarmonic : GspComponent {
  public IGM_paramHarmonic()
      : base("Harmonic Parametrization",
             "igParamHarmonic",
             "Harmonic parametrization of a mesh into a circular shape.",
             "igMesh",
             "07::parametrization") {
  }

  public override Guid ComponentGuid => new("bc1ad1ab-be4f-4b3e-9beb-b15729db8b53");
  public override GH_Exposure Exposure => GH_Exposure.hidden;
  protected override System.Drawing.Bitmap Icon => Properties.Resources.pluginIcon;

  protected override void RegisterInputParams(GH_InputParamManager pManager) {
    pManager.AddMeshParameter("Mesh", "M", "Base mesh.", GH_ParamAccess.item);
    pManager.AddIntegerParameter(
        "Order", "K", "Order of harmonic coordinates (1: harmonic, 2: biharmonic).",
        GH_ParamAccess.item,
        1);
  }

  protected override void RegisterOutputParams(GH_OutputParamManager pManager) {
    pManager.AddPointParameter(
        "UV Coordinates", "UV", "UV coordinates as 3D points (Z=0).", GH_ParamAccess.list);
  }

  protected override void Solve(IGH_DataAccess da) {
    var mesh = new Mesh();
    int order = 1;
    if (!da.GetData(0, ref mesh) || !da.GetData(1, ref order)) return;

    NativeApi.HarmonicParametrizationResult result =
        NativeApi.HarmonicParametrization(mesh, order);
    da.SetDataList(0, result.UV);
  }
}
