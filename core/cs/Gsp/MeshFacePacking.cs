#nullable enable

using System;
using System.Collections.Generic;

namespace Gsp;

// Selects how AddMesh stores the faces of a mesh in the array "F".
internal enum MeshFaces {
  // "F" keeps one row for each input face. It has 3 columns for triangles only, or 4 columns
  // when the mesh has a quad. A triangle is the row (a, b, c, c).
  Auto,
  // "F" has 3 columns. The Rhino adapter converts quads on a duplicate of the mesh.
  // The adapter selects the a-c split when the diagonals are equal within the tolerance.
  Triangles,
  // "F" always has 4 columns. A triangle is the row (a, b, c, c).
  Quads
}

internal readonly struct MeshFaceIndices {
  public MeshFaceIndices(int a, int b, int c) : this(a, b, c, c) { }

  public MeshFaceIndices(int a, int b, int c, int d) {
    A = a;
    B = b;
    C = c;
    D = d;
  }

  public int A { get; }
  public int B { get; }
  public int C { get; }
  public int D { get; }
}

internal static class MeshFacePacking {
  private const double DoublePrecisionStep = 1.0 / 4503599627370496.0;
  private const double SinglePrecisionStep = 1.0 / 8388608.0;

  // Maps each converted triangle row to its input face. Rhino keeps the first row of each
  // input face and appends the second row of each split quad after all input faces, in the
  // sequence of the quads. A split quad (a, b, c, d) has the rows (a, b, c) and (a, c, d), or
  // the rows (a, b, d) and (b, c, d). No other pattern is a split quad: Rhino 8 gave these
  // two patterns for each of 5219 split quads of random meshes. A test of the vertex sets
  // only (core 2.2.0) gave an appended row to a degenerate quad that shares three vertices
  // with the next split quad.
  internal static int[] MapTriangleRowsToSourceFaces(int[] inputFaces, int[] triangleRows) {
    ArgumentNullException.ThrowIfNull(inputFaces);
    ArgumentNullException.ThrowIfNull(triangleRows);
    if (inputFaces.Length % 4 != 0) {
      throw new ArgumentException("the input face array must have four values per face", nameof(inputFaces));
    }
    if (triangleRows.Length % 4 != 0) {
      throw new ArgumentException("the triangle row array must have four values per row", nameof(triangleRows));
    }

    int faceCount = inputFaces.Length / 4;
    int triangleCount = triangleRows.Length / 4;
    if (triangleCount < faceCount) {
      throw new ArgumentException("the converted array has fewer rows than the input face array", nameof(triangleRows));
    }

    int[] sources = new int[triangleCount];
    for (int face = 0; face < faceCount; face++) {
      sources[face] = face;
    }

    int appendedFace = faceCount;
    for (int face = 0; face < faceCount && appendedFace < triangleCount; face++) {
      int input = 4 * face;
      if (inputFaces[input + 2] == inputFaces[input + 3]) {
        continue;
      }
      if (IsSecondTriangleOfQuad(inputFaces, face, triangleRows, appendedFace)) {
        sources[appendedFace] = face;
        appendedFace++;
      }
    }

    if (appendedFace != triangleCount) {
      throw new ArgumentException(
          $"could not map appended triangle row {appendedFace} to an input quad face.");
    }
    return sources;
  }

  // Tests if the diagonals a-c and b-d have the same length within the tolerance: a relative
  // part, and a bound for the rounding of the vertex coordinates. A diagonal of length 0 is
  // not a tie, because Rhino then uses the other diagonal.
  internal static bool DiagonalsAreEqual(double[] vertices,
                                         int a,
                                         int b,
                                         int c,
                                         int d,
                                         bool doublePrecision) {
    ArgumentNullException.ThrowIfNull(vertices);
    if (vertices.Length % 3 != 0) {
      throw new ArgumentException("the vertex array must have three values per vertex", nameof(vertices));
    }
    CheckVertex(vertices, a);
    CheckVertex(vertices, b);
    CheckVertex(vertices, c);
    CheckVertex(vertices, d);

    double p = Distance(vertices, a, c);
    double q = Distance(vertices, b, d);
    double longer = Math.Max(p, q);
    double maximumCoordinate = Math.Max(
        Math.Max(CoordinateMagnitude(vertices, a), CoordinateMagnitude(vertices, b)),
        Math.Max(CoordinateMagnitude(vertices, c), CoordinateMagnitude(vertices, d)));
    double step = maximumCoordinate * (doublePrecision ? DoublePrecisionStep : SinglePrecisionStep);
    return Math.Min(p, q) > 0.0 && Math.Abs(p - q) < Math.Max(1e-6 * longer, 4.0 * step);
  }

  // Changes the two rows of each split quad with equal diagonals to the a-c rows. All other
  // rows keep Rhino's values. Rounding selects the diagonal that Rhino finds shorter in such a
  // quad, so Rhino's rows change when the mesh moves.
  internal static void ReplaceTiedQuadRows(int[] inputFaces,
                                           int[] triangleRows,
                                           double[] vertices,
                                           bool doublePrecision) {
    ArgumentNullException.ThrowIfNull(inputFaces);
    ArgumentNullException.ThrowIfNull(triangleRows);
    ArgumentNullException.ThrowIfNull(vertices);
    int[] sources = MapTriangleRowsToSourceFaces(inputFaces, triangleRows);
    int faceCount = inputFaces.Length / 4;
    for (int row = faceCount; row < sources.Length; row++) {
      int input = 4 * sources[row];
      int a = inputFaces[input];
      int b = inputFaces[input + 1];
      int c = inputFaces[input + 2];
      int d = inputFaces[input + 3];
      if (!DiagonalsAreEqual(vertices, a, b, c, d, doublePrecision)) {
        continue;
      }

      int first = 4 * sources[row];
      triangleRows[first] = a;
      triangleRows[first + 1] = b;
      triangleRows[first + 2] = c;
      triangleRows[first + 3] = c;
      triangleRows[4 * row] = a;
      triangleRows[4 * row + 1] = c;
      triangleRows[4 * row + 2] = d;
      triangleRows[4 * row + 3] = d;
    }
  }

  internal static int[] PackFaces<T>(IReadOnlyList<T> faces,
                                     Func<T, MeshFaceIndices> getIndices,
                                     MeshFaces mode,
                                     out int cols) {
    ArgumentNullException.ThrowIfNull(faces);
    ArgumentNullException.ThrowIfNull(getIndices);
    int count = faces.Count;
    int[] quads = new int[4 * count];
    for (int i = 0; i < count; i++) {
      MeshFaceIndices face = getIndices(faces[i]);
      quads[4 * i] = face.A;
      quads[4 * i + 1] = face.B;
      quads[4 * i + 2] = face.C;
      quads[4 * i + 3] = face.D;
    }
    return PackQuadRows(quads, mode, out cols);
  }

  // The same as PackFaces, for faces that are already 4 indices each, row after row. A
  // triangle is the row (a, b, c, c). Rhino gives this array in one call
  // (MeshFaceList.ToIntArray(false)); a read of each face is a call into native code. The
  // method can return the given array.
  internal static int[] PackQuadRows(int[] quads, MeshFaces mode, out int cols) {
    ArgumentNullException.ThrowIfNull(quads);
    if (quads.Length % 4 != 0) {
      throw new ArgumentException(
          $"the face array has {quads.Length} values, but each face has 4 values", nameof(quads));
    }
    int count = quads.Length / 4;
    int quadCount = 0;
    for (int i = 0; i < count; i++) {
      if (quads[4 * i + 2] != quads[4 * i + 3]) {
        quadCount++;
      }
    }
    if (mode == MeshFaces.Triangles && quadCount > 0) {
      throw new ArgumentException(
          "MeshFaces.Triangles cannot split quad faces; the caller must give triangles.",
          nameof(quads));
    }
    if (mode == MeshFaces.Quads) {
      cols = 4;
      return quads;
    }
    if (mode == MeshFaces.Auto && quadCount > 0) {
      cols = 4;
      return quads;
    }

    cols = 3;
    int[] triangles = new int[3 * count];
    for (int i = 0; i < count; i++) {
      int a = quads[4 * i];
      int b = quads[4 * i + 1];
      int c = quads[4 * i + 2];
      triangles[3 * i] = a;
      triangles[3 * i + 1] = b;
      triangles[3 * i + 2] = c;
    }
    return triangles;
  }

  private static bool IsSecondTriangleOfQuad(int[] inputFaces,
                                             int quadFace,
                                             int[] triangleRows,
                                             int appendedFace) {
    int input = 4 * quadFace;
    int a = inputFaces[input];
    int b = inputFaces[input + 1];
    int c = inputFaces[input + 2];
    int d = inputFaces[input + 3];
    if (a == b || a == c || a == d || b == c || b == d || c == d) {
      return false;
    }

    int first = 4 * quadFace;
    int appended = 4 * appendedFace;
    return (triangleRows[first] == a && triangleRows[first + 1] == b
            && triangleRows[first + 2] == c
            && triangleRows[appended] == a && triangleRows[appended + 1] == c
            && triangleRows[appended + 2] == d)
        || (triangleRows[first] == a && triangleRows[first + 1] == b
            && triangleRows[first + 2] == d
            && triangleRows[appended] == b && triangleRows[appended + 1] == c
            && triangleRows[appended + 2] == d);
  }

  private static double Distance(double[] vertices, int first, int second) {
    int a = 3 * first;
    int b = 3 * second;
    double x = vertices[a] - vertices[b];
    double y = vertices[a + 1] - vertices[b + 1];
    double z = vertices[a + 2] - vertices[b + 2];
    return Math.Sqrt(x * x + y * y + z * z);
  }

  private static void CheckVertex(double[] vertices, int index) {
    if (index < 0 || index >= vertices.Length / 3) {
      throw new ArgumentOutOfRangeException(nameof(index), index, "the vertex index is outside the vertex array");
    }
  }

  private static double CoordinateMagnitude(double[] vertices, int index) {
    int offset = 3 * index;
    return Math.Max(
        Math.Abs(vertices[offset]),
        Math.Max(Math.Abs(vertices[offset + 1]), Math.Abs(vertices[offset + 2])));
  }
}
