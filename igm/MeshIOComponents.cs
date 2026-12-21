#nullable enable

using System;
using System.IO;
using Grasshopper.Kernel;
using Gsp;
using Rhino.Geometry;

namespace igm;

// LoadTriMeshComponent replaces v1 class IGM_read_triangle_mesh, GUID 0b92e0c5-64a1-4edb-97dc-c8df9f9b088c.
public sealed class IGM_read_triangle_mesh : GspComponent {
  public IGM_read_triangle_mesh()
      : base("Load TriMesh",
             "igLoadMesh",
             "Load a triangle mesh directly from disk. Format supported: obj, off, stl, wrl, " +
                 "ply, mesh.",
             "igMesh",
             "01::Info+IO") {
  }

  public override Guid ComponentGuid => new("0b92e0c5-64a1-4edb-97dc-c8df9f9b088c");
  public override GH_Exposure Exposure => GH_Exposure.primary;
  protected override System.Drawing.Bitmap Icon => Properties.Resources.ioReadTriMesh;

  protected override void RegisterInputParams(GH_InputParamManager pManager) {
    pManager.AddTextParameter(
        "File Location", "file", "Mesh file location from disk.", GH_ParamAccess.item);
  }

  protected override void RegisterOutputParams(GH_OutputParamManager pManager) {
    pManager.AddMeshParameter(
        "Mesh", "M", "Mesh geometry if loaded successfully.", GH_ParamAccess.item);
  }

  protected override void Solve(IGH_DataAccess da) {
    string path = string.Empty;
    if (!da.GetData(0, ref path)) return;

    byte[] data;
    try {
      data = File.ReadAllBytes(path);
    } catch (Exception error) when (IsFileSystemError(error)) {
      AddRuntimeMessage(GH_RuntimeMessageLevel.Error, error.Message);
      return;
    }

    string format;
    try {
      format = Path.GetExtension(path).TrimStart('.').ToLowerInvariant();
    } catch (Exception error) when (IsFileSystemError(error)) {
      AddRuntimeMessage(GH_RuntimeMessageLevel.Error, error.Message);
      return;
    }
    NativeApi.ReadMeshResult result = NativeApi.ReadMesh(data, format);
    da.SetData(0, result.Mesh);
  }

  private static bool IsFileSystemError(Exception error) =>
      error is IOException or UnauthorizedAccessException or ArgumentException or
          NotSupportedException or System.Security.SecurityException;
}

// SaveTriMeshComponent replaces v1 class IGM_write_triangle_mesh, GUID fcaceca2-c358-4fc0-8b48-f3d31e861bca.
public sealed class IGM_write_triangle_mesh : GspComponent {
  public IGM_write_triangle_mesh()
      : base("Save TriMesh",
             "igSaveMesh",
             "Save a triangle mesh directly to disk. format supported: obj, off, stl, wrl, ply, " +
                 "mesh.",
             "igMesh",
             "01::Info+IO") {
  }

  public override Guid ComponentGuid => new("fcaceca2-c358-4fc0-8b48-f3d31e861bca");
  public override GH_Exposure Exposure => GH_Exposure.primary;
  protected override System.Drawing.Bitmap Icon => Properties.Resources.ioWriteTriMesh;

  protected override void RegisterInputParams(GH_InputParamManager pManager) {
    pManager.AddMeshParameter("Mesh", "M", "Mesh to save.", GH_ParamAccess.item);
    pManager.AddTextParameter(
        "File Path", "path", "File path to save the mesh to disk.", GH_ParamAccess.item);
    pManager.AddBooleanParameter("Try Save", "T", "Save when TRUE.", GH_ParamAccess.item);
  }

  protected override void RegisterOutputParams(GH_OutputParamManager pManager) {
    pManager.AddTextParameter(
        "Success", "S", "If mesh is saved successfully.", GH_ParamAccess.item);
  }

  protected override void Solve(IGH_DataAccess da) {
    Mesh mesh = new();
    string path = string.Empty;
    bool trySave = false;
    if (!da.GetData(0, ref mesh) || !da.GetData(1, ref path) || !da.GetData(2, ref trySave)) {
      return;
    }
    if (!trySave) return;

    string format;
    try {
      format = Path.GetExtension(path).TrimStart('.').ToLowerInvariant();
    } catch (Exception error) when (IsFileSystemError(error)) {
      AddRuntimeMessage(GH_RuntimeMessageLevel.Error, error.Message);
      return;
    }
    NativeApi.WriteMeshResult result = NativeApi.WriteMesh(mesh, format);
    try {
      File.WriteAllBytes(path, result.Data);
    } catch (Exception error) when (IsFileSystemError(error)) {
      AddRuntimeMessage(GH_RuntimeMessageLevel.Error, error.Message);
      return;
    }

    da.SetData(0, "Success.");
  }

  private static bool IsFileSystemError(Exception error) =>
      error is IOException or UnauthorizedAccessException or ArgumentException or
          NotSupportedException or System.Security.SecurityException;
}
