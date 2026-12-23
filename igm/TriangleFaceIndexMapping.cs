#nullable enable

using System;
using Gsp;
using Rhino.Geometry;

namespace igm;

internal static class TriangleFaceIndexMapping {
  internal static int[] ToInputFaceIndices(Mesh mesh, int[] triangleFaceIndices) {
    if (mesh.Faces.QuadCount == 0) return triangleFaceIndices;

    int[] sourceFaces = mesh.TriangleSourceFaces();
    var inputFaceIndices = new int[triangleFaceIndices.Length];
    for (int i = 0; i < triangleFaceIndices.Length; i++) {
      int triangle = triangleFaceIndices[i];
      if (triangle < 0) {
        inputFaceIndices[i] = triangle;
        continue;
      }
      if (triangle >= sourceFaces.Length) {
        throw new InvalidOperationException(
            $"Triangle index {triangle} is outside the {sourceFaces.Length} triangle rows.");
      }
      inputFaceIndices[i] = sourceFaces[triangle];
    }
    return inputFaceIndices;
  }
}
