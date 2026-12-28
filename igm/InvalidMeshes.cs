#nullable enable

using System;
using Rhino.Geometry;

namespace igm;

// A mesh that Rhino finds invalid. A component does not reject such a mesh: it uses the faces
// that have area and shows a warning. A component that gives the mesh to a mesh function of
// Rhino rejects a mesh that has a face with a vertex index outside the mesh, because that
// function can read outside the vertex array.
internal static class InvalidMeshes {
  internal const string IndexOutsideMesh =
      "A face of the mesh has a vertex index that is not in the mesh.";
  internal const string NoFaceWithArea = "The mesh has no face that has area.";

  // Returns a warning for a mesh that Rhino finds invalid, and null for a valid mesh. The text
  // has the first line of Rhino's reason. `use` says what the component does with the mesh.
  internal static string? Warning(Mesh mesh, string use) {
    if (mesh.IsValidWithLog(out string log)) return null;

    string reason = string.Empty;
    foreach (string line in (log ?? string.Empty).Split('\n')) {
      reason = string.Join(" ", line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
      if (reason.Length > 0) break;
    }
    if (reason.Length > 200) reason = reason.Substring(0, 200);
    return reason.Length == 0
        ? "Rhino finds the mesh not valid. " + use
        : $"Rhino finds the mesh not valid ({reason}). {use}";
  }

  // Returns whether a face has a vertex index that is not a vertex of the mesh.
  internal static bool HasIndexOutsideMesh(Mesh mesh) {
    int vertexCount = mesh.Vertices.Count;
    foreach (int index in mesh.Faces.ToIntArray(false)) {
      if (index < 0 || index >= vertexCount) return true;
    }
    return false;
  }
}
