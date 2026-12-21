#nullable enable

using System;
using System.Collections.Generic;
using Grasshopper.Kernel;
using Gsp;
using Rhino.Geometry;

namespace IgMeshTrial;

// Replaces v1 class igm.IGM_signed_distance (GUID 864f0192-bba2-487c-85ec-0118e564d69d).
public sealed class SignedDistanceComponent : GspComponent {
  public SignedDistanceComponent()
      : base("Signed Distance (v2)",
             "igSignedDist2",
             "Compute the signed distance for the query pts to the given mesh.",
             "igMesh v2",
             "06::measure") {
  }

  public override Guid ComponentGuid => new("c440a337-aa65-4853-b8a0-7f97e0cea06d");

  protected override void RegisterInputParams(GH_InputParamManager pManager) {
    pManager.AddMeshParameter("Mesh", "M", "Input mesh for analysis.", GH_ParamAccess.item);
    pManager.AddPointParameter(
        "QueryPoints", "P", "The points to be queried.", GH_ParamAccess.list);
    pManager.AddIntegerParameter(
        "signed_type",
        "st",
        "The method used for computing signed distance: 1-winding number; 2-default; " +
            "3-unsigned; 4-fast winding number (default).",
        GH_ParamAccess.item,
        4);
    pManager[2].Optional = true;
  }

  protected override void RegisterOutputParams(GH_OutputParamManager pManager) {
    pManager.AddNumberParameter(
        "Signed Distance", "SD", "The smallest signed distances of the queried points.", GH_ParamAccess.list);
    pManager.AddIntegerParameter(
        "Closest Face Index", "FI", "Face indices corresponding to the smallest distances.", GH_ParamAccess.list);
    pManager.AddPointParameter(
        "Closest Point", "CP", "Closest Points to the queried points.", GH_ParamAccess.list);
  }

  protected override void Solve(IGH_DataAccess da) {
    var mesh = new Mesh();
    var queryPoints = new List<Point3d>();
    int signType = 4;
    if (!da.GetData(0, ref mesh) || !da.GetDataList(1, queryPoints)) return;
    _ = da.GetData(2, ref signType);

    NativeApi.SignedDistanceResult result =
        NativeApi.SignedDistance(mesh, queryPoints, signType);
    da.SetDataList(0, result.Distance);
    da.SetDataList(1, result.Face);
    da.SetDataList(2, result.ClosestPoint);
  }
}
