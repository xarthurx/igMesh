#nullable enable

using System;
using System.Collections.Generic;
using Grasshopper.Kernel;
using Gsp;
using Rhino.Geometry;

namespace IgMeshTrial;

// Replaces v1 class igm.IGM_gaussian_curvature (GUID 6d32480e-e790-4b3f-9ad5-1fb638b75ba4).
public sealed class GaussianCurvatureComponent : GspComponent {
  public GaussianCurvatureComponent()
      : base("Gaussian Curvature (v2)",
             "igCurvatureGaussian2",
             "Compute integral of gaussian curvature of the given mesh.",
             "igMesh v2",
             "06::measure") {
  }

  public override Guid ComponentGuid => new("2341f672-5790-4b8f-96cc-8ffdedec05d0");
  public override GH_Exposure Exposure => GH_Exposure.secondary;

  protected override void RegisterInputParams(GH_InputParamManager pManager) {
    pManager.AddMeshParameter("Mesh", "M", "Input mesh for analysis.", GH_ParamAccess.item);
  }

  protected override void RegisterOutputParams(GH_OutputParamManager pManager) {
    pManager.AddNumberParameter(
        "Curvature", "GK", "Gaussian curvature values.", GH_ParamAccess.list);
  }

  protected override void Solve(IGH_DataAccess da) {
    var mesh = new Mesh();
    if (!da.GetData(0, ref mesh)) return;

    NativeApi.GaussianCurvatureResult result = NativeApi.GaussianCurvature(mesh);
    da.SetDataList(0, result.K);
  }
}

// Replaces v1 class igm.IGM_winding_number (GUID c5c7b5c0-2cb4-48e6-903d-0e186c6de25d).
public sealed class FastWindingNumberComponent : GspComponent {
  public FastWindingNumberComponent()
      : base("Winding Number (v2)",
             "igWindingNum2",
             "Compute the winding number for the query pts to the given mesh.",
             "igMesh v2",
             "06::measure") {
  }

  public override Guid ComponentGuid => new("431a4c01-7532-4519-b858-f84422219320");

  protected override void RegisterInputParams(GH_InputParamManager pManager) {
    pManager.AddMeshParameter("Mesh", "M", "Input mesh for analysis.", GH_ParamAccess.item);
    pManager.AddPointParameter(
        "QueryPoints", "P", "The points to be queried.", GH_ParamAccess.list);
  }

  protected override void RegisterOutputParams(GH_OutputParamManager pManager) {
    pManager.AddNumberParameter(
        "Winding Number", "W", "The winding number of the queried points.", GH_ParamAccess.list);
  }

  protected override void Solve(IGH_DataAccess da) {
    var mesh = new Mesh();
    var queryPoints = new List<Point3d>();
    if (!da.GetData(0, ref mesh) || !da.GetDataList(1, queryPoints)) return;

    NativeApi.FastWindingNumberResult result = NativeApi.FastWindingNumber(mesh, queryPoints);
    da.SetDataList(0, result.WindingNumber);
  }
}
