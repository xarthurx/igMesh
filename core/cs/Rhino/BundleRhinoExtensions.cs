#nullable enable

using System;
using System.Collections.Generic;
using Rhino.Geometry;
using static System.FormattableString;

namespace Gsp;

// Converts Rhino geometry to the arrays of a bundle, and the arrays to Rhino geometry.
// core/SPEC.md section 4 has the conventions: points and vectors are n x 3 f64 arrays, and
// a mesh is the arrays "V" (n x 3 f64) and "F" (m x 3 or m x 4 i32).
//
// Methods that use Mesh need Rhino. The other methods use plain structs, so tests can run
// them without Rhino.
internal static class BundleRhinoExtensions {
  // Adds one point as a 1 x 3 array.
  public static Bundle AddPoint(this Bundle bundle, string name, Point3d point) {
    return bundle.Add(name, new[] { point.X, point.Y, point.Z }, 1, 3);
  }

  // Adds points as an n x 3 array. Row i is point i.
  public static Bundle AddPoints(this Bundle bundle, string name, IReadOnlyList<Point3d> points) {
    ArgumentNullException.ThrowIfNull(points);
    int count = points.Count;
    double[] data = new double[3 * count];
    for (int i = 0; i < count; i++) {
      Point3d point = points[i];
      data[3 * i] = point.X;
      data[3 * i + 1] = point.Y;
      data[3 * i + 2] = point.Z;
    }
    return bundle.Add(name, data, count, 3);
  }

  // Adds one vector as a 1 x 3 array.
  public static Bundle AddVector(this Bundle bundle, string name, Vector3d vector) {
    return bundle.Add(name, new[] { vector.X, vector.Y, vector.Z }, 1, 3);
  }

  // Adds vectors as an n x 3 array. Row i is vector i.
  public static Bundle AddVectors(this Bundle bundle, string name, IReadOnlyList<Vector3d> vectors) {
    ArgumentNullException.ThrowIfNull(vectors);
    int count = vectors.Count;
    double[] data = new double[3 * count];
    for (int i = 0; i < count; i++) {
      Vector3d vector = vectors[i];
      data[3 * i] = vector.X;
      data[3 * i + 1] = vector.Y;
      data[3 * i + 2] = vector.Z;
    }
    return bundle.Add(name, data, count, 3);
  }

  // Adds a transformation as a 4 x 4 array. Element (r, c) of the array is transform[r, c].
  public static Bundle AddTransform(this Bundle bundle, string name, Transform transform) {
    double[] data = new double[16];
    for (int r = 0; r < 4; r++) {
      for (int c = 0; c < 4; c++) {
        data[4 * r + c] = transform[r, c];
      }
    }
    return bundle.Add(name, data, 4, 4);
  }

  // Reads a transform from a 4 x 4 f64 array. Element (r, c) is transform[r, c].
  public static Transform GetTransform(this Bundle bundle, string name) {
    double[] data = bundle.GetDoubles(name, 4);
    if (bundle.Rows(name) != 4 || data.Length != 16) {
      throw Bad(Invariant($"array \"{name}\" must have shape 4 x 4, but its shape is {bundle.Rows(name)} x 4"));
    }
    Transform transform = Transform.Identity;
    for (int r = 0; r < 4; r++) {
      for (int c = 0; c < 4; c++) {
        transform[r, c] = data[4 * r + c];
      }
    }
    return transform;
  }

  // Reads one point: an f64 array with 1 row and 3 columns.
  public static Point3d GetPoint(this Bundle bundle, string name) {
    double[] xyz = GetOneRow(bundle, name);
    return new Point3d(xyz[0], xyz[1], xyz[2]);
  }

  // Reads points: an f64 array with 3 columns. Point i is row i.
  public static Point3d[] GetPoints(this Bundle bundle, string name) {
    double[] data = bundle.GetDoubles(name, 3);
    Point3d[] points = new Point3d[data.Length / 3];
    for (int i = 0; i < points.Length; i++) {
      points[i] = new Point3d(data[3 * i], data[3 * i + 1], data[3 * i + 2]);
    }
    return points;
  }

  // Reads one vector: an f64 array with 1 row and 3 columns.
  public static Vector3d GetVector(this Bundle bundle, string name) {
    double[] xyz = GetOneRow(bundle, name);
    return new Vector3d(xyz[0], xyz[1], xyz[2]);
  }

  // Reads vectors: an f64 array with 3 columns. Vector i is row i.
  public static Vector3d[] GetVectors(this Bundle bundle, string name) {
    double[] data = bundle.GetDoubles(name, 3);
    Vector3d[] vectors = new Vector3d[data.Length / 3];
    for (int i = 0; i < vectors.Length; i++) {
      vectors[i] = new Vector3d(data[3 * i], data[3 * i + 1], data[3 * i + 2]);
    }
    return vectors;
  }

  // Adds a mesh as the arrays "V" and "F". If the prefix is not empty, the names are
  // "<prefix>.V" and "<prefix>.F". The vertices keep double precision. This method does not
  // change the mesh.
  public static Bundle AddMesh(this Bundle bundle,
                               Mesh mesh,
                               string prefix = "",
                               MeshFaces faces = MeshFaces.Auto) {
    ArgumentNullException.ThrowIfNull(mesh);
    // One call into Rhino gives all faces, 4 indices each, with D == C for a triangle. A read
    // of each face is one call into native code: 200,000 calls for a mesh with 200,000 faces.
    bool converted = faces == MeshFaces.Triangles && mesh.Faces.QuadCount > 0;
    int[] rows = converted
        ? TriangulatedRows(mesh)
        : mesh.Faces.ToIntArray(false);
    int cols;
    int[] indices = converted || rows.Length == 4 * mesh.Faces.Count
        ? MeshFacePacking.PackQuadRows(rows, faces, out cols)
        : MeshFacePacking.PackFaces(
            mesh.Faces,
            static face => new MeshFaceIndices(face.A, face.B, face.C, face.D),
            faces,
            out cols);
    return bundle.AddPoints(MeshName(prefix, "V"), mesh.Vertices.ToPoint3dArray())
        .Add(MeshName(prefix, "F"), indices, indices.Length / cols, cols);
  }

  // Returns the input face for each row that AddMesh writes in triangle mode. With no quads,
  // the triangle rows keep the input face indices. Rhino appends a row for each quad that it
  // converts to two triangles, after the input faces and in quad order. A degenerate quad can
  // keep one triangle and have no appended row.
  public static int[] TriangleSourceFaces(this Mesh mesh) {
    ArgumentNullException.ThrowIfNull(mesh);
    int faceCount = mesh.Faces.Count;
    if (mesh.Faces.QuadCount == 0) {
      int[] identity = new int[faceCount];
      for (int face = 0; face < faceCount; face++) {
        identity[face] = face;
      }
      return identity;
    }

    int[] rows = TriangulatedRows(mesh);
    int triangleCount = rows.Length / 4;
    if (rows.Length % 4 != 0 || triangleCount < faceCount) {
      throw new GspException(
          GspStatus.InternalError,
          "Rhino returned an invalid face array after converting quads to triangles.");
    }

    int[] sources = new int[triangleCount];
    for (int face = 0; face < faceCount; face++) {
      sources[face] = face;
    }

    int appendedFace = faceCount;
    for (int face = 0; face < faceCount; face++) {
      MeshFace quad = mesh.Faces[face];
      if (!quad.IsQuad || appendedFace == triangleCount) {
        continue;
      }
      if (IsSecondTriangleOfQuad(rows, face, appendedFace, quad)) {
        sources[appendedFace] = face;
        appendedFace++;
      }
    }

    if (appendedFace != triangleCount) {
      throw new GspException(
          GspStatus.InternalError,
          $"could not map appended triangle row {appendedFace} to an input quad face.");
    }
    return sources;
  }

  // Reads a mesh from the arrays "V" and "F", or from "<prefix>.V" and "<prefix>.F". The
  // mesh has each vertex of "V" at the same index, in double precision. In an "F" with 4
  // columns, a row with c == d is a triangle. Throws GspException (BadInput) if a face has
  // a vertex index that is not in "V".
  public static Mesh GetMesh(this Bundle bundle, string prefix = "") {
    string faceName = MeshName(prefix, "F");
    Point3d[] vertices = bundle.GetPoints(MeshName(prefix, "V"));
    int[] indices = bundle.GetInts(faceName);
    // A column count that an int cannot contain stays a count that is not 3 or 4.
    int cols = (int)Math.Min(bundle.Cols(faceName), int.MaxValue);
    // Validate each index before Rhino gets the faces. A bad index can stop Rhino.
    MeshFace[] faces = UnpackFaces(indices, cols, vertices.Length, faceName);

    Mesh mesh = new Mesh();
    // Select double precision before the vertices are added. If not, Rhino rounds them to
    // single precision.
    mesh.Vertices.UseDoublePrecisionVertices = true;
    mesh.Vertices.AddVertices(vertices);
    mesh.Faces.AddFaces(faces);
    // Rhino needs the normals to shade the mesh. This method does not call Compact(): it
    // removes the vertices that no face uses, and thus changes the vertex indices.
    mesh.Normals.ComputeNormals();
    return mesh;
  }

  // Converts a face array in row-major order to mesh faces. Throws GspException (BadInput)
  // if the column count is not 3 or 4, or if a vertex index is not in the mesh.
  // `arrayName` is the name of the array in the messages. This method uses no native code
  // of Rhino.
  internal static MeshFace[] UnpackFaces(int[] indices, int cols, int vertexCount, string arrayName) {
    ArgumentNullException.ThrowIfNull(indices);
    if (cols != 3 && cols != 4) {
      throw Bad(Invariant($"array \"{arrayName}\" must have 3 or 4 columns, but its column count is {cols}"));
    }
    if (indices.Length % cols != 0) {
      throw Bad(Invariant($"array \"{arrayName}\" has {cols} columns, but its {indices.Length} values do not fill all rows"));
    }
    MeshFace[] faces = new MeshFace[indices.Length / cols];
    for (int f = 0; f < faces.Length; f++) {
      int row = cols * f;
      for (int k = 0; k < cols; k++) {
        int v = indices[row + k];
        if (v < 0 || v >= vertexCount) {
          throw Bad(Invariant($"face {f} of array \"{arrayName}\" has the vertex index {v}, but the mesh has {vertexCount} vertices"));
        }
      }
      // A face with 3 indices is a triangle. Rhino also reads a face with c == d as a
      // triangle.
      faces[f] = cols == 3
          ? new MeshFace(indices[row], indices[row + 1], indices[row + 2])
          : new MeshFace(indices[row], indices[row + 1], indices[row + 2], indices[row + 3]);
    }
    return faces;
  }

  // Returns the values of an f64 array with 3 columns. Throws if the array does not have
  // exactly 1 row.
  private static double[] GetOneRow(Bundle bundle, string name) {
    double[] data = bundle.GetDoubles(name, 3);
    if (data.Length != 3) {
      throw Bad(Invariant($"array \"{name}\" must have 1 row, but its shape is {data.Length / 3} x 3"));
    }
    return data;
  }

  // Returns the name of a mesh array: "V" or "F", or "<prefix>.V" or "<prefix>.F".
  private static string MeshName(string prefix, string name) {
    return string.IsNullOrEmpty(prefix) ? name : prefix + "." + name;
  }

  private static int[] TriangulatedRows(Mesh mesh) {
    using Mesh duplicate = mesh.DuplicateMesh();
    duplicate.Faces.ConvertQuadsToTriangles();
    return duplicate.Faces.ToIntArray(false);
  }

  private static bool IsSecondTriangleOfQuad(int[] rows,
                                             int quadFace,
                                             int appendedFace,
                                             MeshFace quad) {
    if (quad.A == quad.B || quad.A == quad.C || quad.A == quad.D
        || quad.B == quad.C || quad.B == quad.D || quad.C == quad.D) {
      return false;
    }

    int appended = 4 * appendedFace;
    int first = 4 * quadFace;
    if (!QuadContains(quad, rows[appended])
        || !QuadContains(quad, rows[appended + 1])
        || !QuadContains(quad, rows[appended + 2])) {
      return false;
    }

    return (TriangleContains(rows, first, quad.A) || TriangleContains(rows, appended, quad.A))
        && (TriangleContains(rows, first, quad.B) || TriangleContains(rows, appended, quad.B))
        && (TriangleContains(rows, first, quad.C) || TriangleContains(rows, appended, quad.C))
        && (TriangleContains(rows, first, quad.D) || TriangleContains(rows, appended, quad.D));
  }

  private static bool QuadContains(MeshFace quad, int vertex) {
    return quad.A == vertex || quad.B == vertex || quad.C == vertex || quad.D == vertex;
  }

  private static bool TriangleContains(int[] rows, int offset, int vertex) {
    return rows[offset] == vertex || rows[offset + 1] == vertex || rows[offset + 2] == vertex;
  }

  private static GspException Bad(string message) {
    return new GspException(GspStatus.BadInput, message);
  }
}
