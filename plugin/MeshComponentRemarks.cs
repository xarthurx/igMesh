#nullable enable

using Rhino.Geometry;

namespace IgMeshTrial;

internal static class MeshComponentRemarks {
  internal static bool TryGetTriangleSplitRemark(Mesh mesh, out string remark) {
    int quadCount = mesh.Faces.QuadCount;
    int triangleCount = mesh.Faces.TriangleCount;

    if (quadCount == 0) {
      remark = string.Empty;
      return false;
    }

    int splitTriangleCount = triangleCount + 2 * quadCount;
    string quadLabel = quadCount == 1 ? "quad" : "quads";
    string triangleLabel = triangleCount == 1 ? "triangle" : "triangles";
    string splitTriangleLabel = splitTriangleCount == 1 ? "triangle" : "triangles";
    remark = $"The input has {quadCount} {quadLabel} and {triangleCount} {triangleLabel}. " +
             $"This component splits each quad into two triangles: " +
             $"{splitTriangleCount} {splitTriangleLabel}.";
    return true;
  }
}
