#nullable enable

using Rhino.Geometry;
using Gsp;

namespace igm;

internal static class MeshComponentRemarks {
  internal static bool TryGetTriangleSplitRemark(Mesh mesh, out string remark) {
    int quadCount = mesh.Faces.QuadCount;
    int triangleCount = mesh.Faces.TriangleCount;

    if (quadCount == 0) {
      remark = string.Empty;
      return false;
    }

    int splitTriangleCount = mesh.TriangleSourceFaces().Length;
    string quadLabel = quadCount == 1 ? "quad" : "quads";
    string triangleLabel = triangleCount == 1 ? "triangle" : "triangles";
    string splitTriangleLabel = splitTriangleCount == 1 ? "triangle" : "triangles";
    remark = $"The input has {quadCount} {quadLabel} and {triangleCount} {triangleLabel}. " +
             $"Rhino Triangulate (ConvertQuadsToTriangles) splits each quad along its shorter " +
             $"diagonal. If the two diagonals of a quad have the same length within the " +
             $"precision of the vertices, igMesh splits the quad from its first corner to its " +
             $"third corner. The first triangle keeps the quad face index. The second triangles " +
             $"follow after the last face. The native function receives {splitTriangleCount} " +
             $"{splitTriangleLabel}.";
    return true;
  }
}
