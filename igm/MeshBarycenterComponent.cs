#nullable enable

using System;
using Grasshopper.Kernel;
using Gsp;
using Rhino.Geometry;

namespace igm;

// BarycenterComponent replaces v1 class IGM_barycenter, GUID 532f1fab-c27e-4795-99d4-efb55cabc1d4.
public sealed class IGM_barycenter : GspComponent {
  public IGM_barycenter()
      : base("Barycenter",
             "igBarycenter",
             "compute the barycenter of each triangle of the given mesh.",
             "igMesh",
             "02::Properties") {
  }

  public override Guid ComponentGuid => new("532f1fab-c27e-4795-99d4-efb55cabc1d4");
  public override GH_Exposure Exposure => GH_Exposure.primary;
  protected override System.Drawing.Bitmap Icon => Properties.Resources.meshBarycenter;

  protected override void RegisterInputParams(GH_InputParamManager pManager) {
    pManager.AddMeshParameter("Mesh", "M", "Input mesh for analysis.", GH_ParamAccess.item);
  }

  protected override void RegisterOutputParams(GH_OutputParamManager pManager) {
    pManager.AddPointParameter(
        "Barycenters", "BC", "The barycenters of the input mesh's faces.", GH_ParamAccess.list);
  }

  protected override void Solve(IGH_DataAccess da) {
    Mesh mesh = new();
    if (!da.GetData(0, ref mesh)) return;

    NativeApi.FaceBarycentersResult result = NativeApi.FaceBarycenters(mesh);
    da.SetDataList(0, result.Barycenters);
  }
}
