#nullable enable

using System;
using Gsp;
using Rhino.Geometry;

namespace igm;

internal static class TriangleFaceIndexMapping {
  internal static int[] ToInputFaceIndices(Mesh mesh, int[] triangleFaceIndices) {
    // Rhino does not count a face with a repeated vertex index as a quad or as a triangle,
    // and such a face can get a second triangle row. Thus the triangle rows are the input
    // faces only if Rhino counts each face as a triangle.
    if (mesh.Faces.TriangleCount == mesh.Faces.Count) return triangleFaceIndices;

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
