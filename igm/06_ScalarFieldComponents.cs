#nullable enable

using System;
using System.Collections.Generic;
using Grasshopper.Kernel;
using Gsp;
using Rhino.Geometry;

namespace igm;

// Replaces v1 class igm.IGM_constrained_scalar (GUID 35e7181a-b972-11ec-8422-0242ac120002).
public sealed class IGM_constrained_scalar : GspComponent {
  public IGM_constrained_scalar()
      : base("Constrained Scalar",
             "igConstrainedScalar",
             "Compute a scalar field based on any vertex-based constraints.",
             "igMesh",
             "09::Utils") {
  }

  public override Guid ComponentGuid => new("35e7181a-b972-11ec-8422-0242ac120002");
  public override GH_Exposure Exposure => GH_Exposure.primary;
  protected override System.Drawing.Bitmap Icon => Properties.Resources.meshConstrainedScalar;

  protected override void RegisterInputParams(GH_InputParamManager pManager) {
    pManager.AddMeshParameter("Mesh", "M", "Input mesh for analysis.", GH_ParamAccess.item);
    pManager.AddIntegerParameter(
        "Constraint Index", "conI", "Vertex indices to be constrained.", GH_ParamAccess.list);
    pManager.AddNumberParameter(
        "Constraint Value", "conV", "Values (in [0, 1]) to constrain with.", GH_ParamAccess.list);
  }

  protected override void RegisterOutputParams(GH_OutputParamManager pManager) {
    pManager.AddNumberParameter(
        "Mesh Scalar", "S", "Scalar values for the vertices.", GH_ParamAccess.list);
  }

  protected override void Solve(IGH_DataAccess da) {
    var mesh = new Mesh();
    var indices = new List<int>();
    var values = new List<double>();
    if (!da.GetData(0, ref mesh) || !da.GetDataList(1, indices) || !da.GetDataList(2, values)) return;

    if (indices.Count == 0 || values.Count == 0) {
      AddRuntimeMessage(
          GH_RuntimeMessageLevel.Warning,
          "# of vertices and constrained values need to be > 0.");
      return;
    }
    if (indices.Count != values.Count) {
      AddRuntimeMessage(
          GH_RuntimeMessageLevel.Error,
          $"Got {indices.Count} constraint indices but {values.Count} constraint values; " +
              "each index needs exactly one value.");
      return;
    }
    foreach (double value in values) {
      if (value < 0.0 || value > 1.0) {
        AddRuntimeMessage(
            GH_RuntimeMessageLevel.Error,
            "constrained value should be in [0, 1].");
        return;
      }
    }

    NativeApi.ConstrainedScalarResult result =
        NativeApi.ConstrainedScalar(mesh, indices.ToArray(), values.ToArray());
    da.SetDataList(0, result.S);
  }
}
