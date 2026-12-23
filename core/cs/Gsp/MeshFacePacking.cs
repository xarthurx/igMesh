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
  // PackQuadRows throws if a quad reaches it because the geometry selects the diagonal.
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
}
