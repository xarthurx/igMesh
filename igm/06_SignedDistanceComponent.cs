#nullable enable

using System;
using System.Collections.Generic;
using Grasshopper.Kernel;
using Gsp;
using Rhino.Geometry;

namespace igm;

// Replaces v1 class igm.IGM_signed_distance (GUID 864f0192-bba2-487c-85ec-0118e564d69d).
public sealed class IGM_signed_distance : GspComponent {
  public IGM_signed_distance()
      : base("Signed Distance",
             "igSignedDist",
             "Compute the signed distance for the query points to the given mesh.",
             "igMesh",
             "06::measure") {
  }

  public override Guid ComponentGuid => new("864f0192-bba2-487c-85ec-0118e564d69d");
  public override GH_Exposure Exposure => GH_Exposure.primary;
  protected override System.Drawing.Bitmap Icon => Properties.Resources.meshSignedDist;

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
    int[] faceIndices = TriangleFaceIndexMapping.ToInputFaceIndices(mesh, result.Face);
    da.SetDataList(0, result.Distance);
    da.SetDataList(1, faceIndices);
    da.SetDataList(2, result.ClosestPoint);
    if (MeshComponentRemarks.TryGetTriangleSplitRemark(mesh, out string remark)) {
      AddRuntimeMessage(GH_RuntimeMessageLevel.Remark, remark);
    }
  }
}
