#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;
using Gsp;

namespace IgMesh.Tests;

internal static class MeshFixtures {
  public static Bundle Mesh(double[] vertices, int vertexCount, int[] faces, int faceCount, int faceSize) =>
      new Bundle().Add("V", vertices, vertexCount, 3).Add("F", faces, faceCount, faceSize);

  public static Bundle TwoTriangleSquare(bool includeUnusedVertex = false) {
    double[] vertices = includeUnusedVertex
        ? new double[] { 0, 0, 0, 1, 0, 0, 1, 1, 0, 0, 1, 0, 2, 2, 0 }
        : new double[] { 0, 0, 0, 1, 0, 0, 1, 1, 0, 0, 1, 0 };
    return Mesh(vertices, includeUnusedVertex ? 5 : 4,
                new[] { 0, 1, 2, 0, 2, 3 }, 2, 3);
  }

  public static Bundle PinchedBoundary() => Mesh(
      new double[] { 0, 0, 0, 1, 0, 0, 0, 1, 0, -1, 0, 0, 0, -1, 0 }, 5,
      new[] { 0, 1, 2, 0, 3, 4 }, 2, 3);

  public static Bundle ThreeTrianglesOnOneEdge() => Mesh(
      new double[] { 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, -1, 0, 0, 0, 1 }, 5,
      new[] { 0, 1, 2, 1, 0, 3, 0, 1, 4 }, 3, 3);

  public static Bundle TriangleGrid(int cells = 3, double scale = 1, bool alternate = false) {
    int side = cells + 1;
    double[] vertices = new double[side * side * 3];
    for (int y = 0; y < side; y++) {
      for (int x = 0; x < side; x++) {
        int offset = 3 * (y * side + x);
        vertices[offset] = x * scale;
        vertices[offset + 1] = y * scale;
      }
    }
    int[] faces = new int[cells * cells * 6];
    int next = 0;
    for (int y = 0; y < cells; y++) {
      for (int x = 0; x < cells; x++) {
        int a = y * side + x;
        int b = a + 1;
        int d = a + side;
        int c = d + 1;
        if (alternate) {
          faces[next++] = a;
          faces[next++] = b;
          faces[next++] = d;
          faces[next++] = b;
          faces[next++] = c;
          faces[next++] = d;
        } else {
          faces[next++] = a;
          faces[next++] = b;
          faces[next++] = c;
          faces[next++] = a;
          faces[next++] = c;
          faces[next++] = d;
        }
      }
    }
    return Mesh(vertices, side * side, faces, cells * cells * 2, 3);
  }

  public static Bundle WeldedCubeTriangles(int cells, double rotationRadians = 0.0) {
    var vertexIndices = new Dictionary<(int X, int Y, int Z), int>();
    var vertices = new List<double>();
    var faces = new List<int>();

    int Vertex(int face, int x, int y) {
      (int X, int Y, int Z) point = face switch {
        0 => (x, y, cells),
        1 => (x, cells - y, 0),
        2 => (cells, x, y),
        3 => (0, x, cells - y),
        4 => (cells - x, cells, y),
        5 => (x, 0, y),
        _ => throw new ArgumentOutOfRangeException(nameof(face)),
      };
      if (vertexIndices.TryGetValue(point, out int index)) {
        return index;
      }
      index = vertexIndices.Count;
      vertexIndices.Add(point, index);
      vertices.Add(point.X / (double)cells);
      vertices.Add(point.Y / (double)cells);
      vertices.Add(point.Z / (double)cells);
      return index;
    }

    for (int face = 0; face < 6; face++) {
      for (int y = 0; y < cells; y++) {
        for (int x = 0; x < cells; x++) {
          int a = Vertex(face, x, y);
          int b = Vertex(face, x + 1, y);
          int c = Vertex(face, x + 1, y + 1);
          int d = Vertex(face, x, y + 1);
          faces.Add(a);
          faces.Add(b);
          faces.Add(c);
          faces.Add(a);
          faces.Add(c);
          faces.Add(d);
        }
      }
    }

    if (rotationRadians != 0.0) {
      double inverseLength = 1.0 / Math.Sqrt(14.0);
      double axisX = inverseLength;
      double axisY = 2.0 * inverseLength;
      double axisZ = 3.0 * inverseLength;
      double cosine = Math.Cos(rotationRadians);
      double sine = Math.Sin(rotationRadians);
      for (int vertex = 0; vertex < vertexIndices.Count; vertex++) {
        int offset = 3 * vertex;
        double x = vertices[offset];
        double y = vertices[offset + 1];
        double z = vertices[offset + 2];
        double dot = axisX * x + axisY * y + axisZ * z;
        vertices[offset] = x * cosine + (axisY * z - axisZ * y) * sine +
                           axisX * dot * (1.0 - cosine);
        vertices[offset + 1] = y * cosine + (axisZ * x - axisX * z) * sine +
                               axisY * dot * (1.0 - cosine);
        vertices[offset + 2] = z * cosine + (axisX * y - axisY * x) * sine +
                              axisZ * dot * (1.0 - cosine);
      }
    }

    return Mesh(vertices.ToArray(), vertexIndices.Count, faces.ToArray(), faces.Count / 3, 3);
  }

  public static Bundle WarpedQuadGrid() {
    double[] vertices = {
      0, 0, 0, 1, 0, 0, 2, 0, 0,
      0, 1, 0, 1, 1, 0.8, 2, 1, 0,
      0, 2, 0, 1, 2, 0, 2, 2, 0
    };
    int[] faces = {
      0, 1, 4, 3,
      1, 2, 5, 4,
      3, 4, 7, 6,
      4, 5, 8, 7
    };
    return Mesh(vertices, 9, faces, 4, 4);
  }

  public static Bundle Octahedron() {
    double[] vertices = {
      1, 0, 0, -1, 0, 0, 0, 1, 0,
      0, -1, 0, 0, 0, 1, 0, 0, -1
    };
    int[] faces = {
      4, 0, 2, 4, 2, 1, 4, 1, 3, 4, 3, 0,
      5, 2, 0, 5, 1, 2, 5, 3, 1, 5, 0, 3
    };
    return Mesh(vertices, 6, faces, 8, 3);
  }

  public static Bundle MixedSquarePyramid() => Mesh(
      new double[] {
        -1, -1, 0, 1, -1, 0, 1, 1, 0, -1, 1, 0, 0, 0, 1
      }, 5,
      new[] {
        0, 3, 2, 1,
        0, 1, 4, 4,
        1, 2, 4, 4,
        2, 3, 4, 4,
        3, 0, 4, 4
      }, 5, 4);

  public static Bundle MixedSquarePyramidTriangles() => Mesh(
      new double[] {
        -1, -1, 0, 1, -1, 0, 1, 1, 0, -1, 1, 0, 0, 0, 1
      }, 5,
      new[] {
        0, 3, 2, 0, 2, 1,
        0, 1, 4, 1, 2, 4, 2, 3, 4, 3, 0, 4
      }, 6, 3);

  public static Bundle MixedSquarePyramidAlternateTriangles() => Mesh(
      new double[] {
        -1, -1, 0, 1, -1, 0, 1, 1, 0, -1, 1, 0, 0, 0, 1
      }, 5,
      new[] {
        0, 3, 1, 3, 2, 1,
        0, 1, 4, 1, 2, 4, 2, 3, 4, 3, 0, 4
      }, 6, 3);

  public static Bundle MixedSquarePyramidTrianglesWithUnusedVertex() => Mesh(
      new double[] {
        -1, -1, 0, 1, -1, 0, 1, 1, 0, -1, 1, 0,
        0, 0, 1, 2, 2, 0
      }, 6,
      new[] {
        0, 3, 2, 0, 2, 1,
        0, 1, 4, 1, 2, 4, 2, 3, 4, 3, 0, 4
      }, 6, 3);

  public static Bundle MixedSquarePyramidTrianglesWithDegenerateTriangle() => Mesh(
      new double[] {
        -1, -1, 0, 1, -1, 0, 1, 1, 0, -1, 1, 0,
        0, 0, 1, 0, -1, 0
      }, 6,
      new[] {
        0, 3, 2, 0, 2, 1,
        0, 1, 4, 1, 2, 4, 2, 3, 4, 3, 0, 4,
        0, 5, 1
      }, 7, 3);

  public static Bundle TwoTetrahedraSharingVertex() => Mesh(
      new double[] {
        0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0, 1,
        -1, 0, 0, 0, -1, 0, 0, 0, -1
      }, 7,
      new[] {
        1, 2, 3, 0, 3, 2, 0, 1, 3, 0, 2, 1,
        4, 6, 5, 0, 5, 6, 0, 6, 4, 0, 4, 5
      }, 8, 3);

  public static Bundle MixedSquarePyramidWithDegenerateTriangle() => Mesh(
      new double[] {
        -1, -1, 0, 1, -1, 0, 1, 1, 0, -1, 1, 0,
        0, 0, 1, 0, -1, 0
      }, 6,
      new[] {
        0, 3, 2, 1,
        0, 1, 4, 4,
        1, 2, 4, 4,
        2, 3, 4, 4,
        3, 0, 4, 4,
        0, 5, 1, 1
      }, 6, 4);

  public static Bundle TwoScaleDisconnectedTriangles() => Mesh(
      new double[] {
        0, 0, 0, 1, 0, 0, 0, 1, 0,
        1e15 - 2, 0, 0, 1e15, 0, 0, 1e15 - 2, 2, 0
      }, 6,
      new[] { 0, 1, 2, 3, 4, 5 }, 2, 3);

  public static Bundle TwoScaleTrianglesSharingVertex() => Mesh(
      new double[] {
        0, 0, 0, 1, 0, 0, 0, 1, 0,
        1e15, 0, 2, 1e15, 0, 0
      }, 5,
      new[] { 0, 1, 2, 0, 3, 4 }, 2, 3);

  public static Bundle Sphere(double radius, int subdivisions = 2) {
    double phi = (1.0 + Math.Sqrt(5.0)) / 2.0;
    List<double[]> vertices = new() {
      new[] { -1.0, phi, 0.0 }, new[] { 1.0, phi, 0.0 },
      new[] { -1.0, -phi, 0.0 }, new[] { 1.0, -phi, 0.0 },
      new[] { 0.0, -1.0, phi }, new[] { 0.0, 1.0, phi },
      new[] { 0.0, -1.0, -phi }, new[] { 0.0, 1.0, -phi },
      new[] { phi, 0.0, -1.0 }, new[] { phi, 0.0, 1.0 },
      new[] { -phi, 0.0, -1.0 }, new[] { -phi, 0.0, 1.0 }
    };
    List<int[]> faces = new() {
      new[] { 0, 11, 5 }, new[] { 0, 5, 1 }, new[] { 0, 1, 7 }, new[] { 0, 7, 10 },
      new[] { 0, 10, 11 }, new[] { 1, 5, 9 }, new[] { 5, 11, 4 }, new[] { 11, 10, 2 },
      new[] { 10, 7, 6 }, new[] { 7, 1, 8 }, new[] { 3, 9, 4 }, new[] { 3, 4, 2 },
      new[] { 3, 2, 6 }, new[] { 3, 6, 8 }, new[] { 3, 8, 9 }, new[] { 4, 9, 5 },
      new[] { 2, 4, 11 }, new[] { 6, 2, 10 }, new[] { 8, 6, 7 }, new[] { 9, 8, 1 }
    };

    foreach (double[] point in vertices) {
      double length = Math.Sqrt(point[0] * point[0] + point[1] * point[1] + point[2] * point[2]);
      for (int axis = 0; axis < 3; axis++) {
        point[axis] = radius * point[axis] / length;
      }
    }

    for (int level = 0; level < subdivisions; level++) {
      Dictionary<long, int> midpoints = new();
      int Midpoint(int a, int b) {
        int lo = Math.Min(a, b);
        int hi = Math.Max(a, b);
        long key = ((long)lo << 32) | (uint)hi;
        if (midpoints.TryGetValue(key, out int found)) {
          return found;
        }
        double[] p = {
          vertices[a][0] + vertices[b][0],
          vertices[a][1] + vertices[b][1],
          vertices[a][2] + vertices[b][2]
        };
        double length = Math.Sqrt(p[0] * p[0] + p[1] * p[1] + p[2] * p[2]);
        for (int axis = 0; axis < 3; axis++) {
          p[axis] = radius * p[axis] / length;
        }
        int index = vertices.Count;
        vertices.Add(p);
        midpoints.Add(key, index);
        return index;
      }

      List<int[]> refined = new(faces.Count * 4);
      foreach (int[] face in faces) {
        int a = face[0];
        int b = face[1];
        int c = face[2];
        int ab = Midpoint(a, b);
        int bc = Midpoint(b, c);
        int ca = Midpoint(c, a);
        refined.Add(new[] { a, ab, ca });
        refined.Add(new[] { ab, b, bc });
        refined.Add(new[] { ca, bc, c });
        refined.Add(new[] { ab, bc, ca });
      }
      faces = refined;
    }

    double[] flatVertices = new double[vertices.Count * 3];
    for (int i = 0; i < vertices.Count; i++) {
      Array.Copy(vertices[i], 0, flatVertices, i * 3, 3);
    }
    int[] flatFaces = new int[faces.Count * 3];
    for (int i = 0; i < faces.Count; i++) {
      Array.Copy(faces[i], 0, flatFaces, i * 3, 3);
    }
    return Mesh(flatVertices, vertices.Count, flatFaces, faces.Count, 3);
  }

  public static Bundle SpherePatch(double radius) {
    Bundle sphere = Sphere(radius, subdivisions: 2);
    double[] vertices = sphere.GetDoubles("V", 3);
    int[] faces = sphere.GetInts("F", 3);
    HashSet<int>[] neighbors = new HashSet<int>[vertices.Length / 3];
    for (int i = 0; i < neighbors.Length; i++) {
      neighbors[i] = new HashSet<int>();
    }
    for (int f = 0; f < faces.Length; f += 3) {
      for (int k = 0; k < 3; k++) {
        int a = faces[f + k];
        int b = faces[f + (k + 1) % 3];
        neighbors[a].Add(b);
        neighbors[b].Add(a);
      }
    }

    int[] distance = Enumerable.Repeat(-1, neighbors.Length).ToArray();
    Queue<int> queue = new();
    distance[0] = 0;
    queue.Enqueue(0);
    while (queue.Count > 0) {
      int current = queue.Dequeue();
      if (distance[current] == 3) {
        continue;
      }
      foreach (int neighbor in neighbors[current]) {
        if (distance[neighbor] < 0) {
          distance[neighbor] = distance[current] + 1;
          queue.Enqueue(neighbor);
        }
      }
    }

    int[] patchVertices = Enumerable.Range(0, distance.Length)
        .Where(index => distance[index] >= 0 && distance[index] <= 3).ToArray();
    Dictionary<int, int> remap = new();
    double[] patchPoints = new double[patchVertices.Length * 3];
    for (int i = 0; i < patchVertices.Length; i++) {
      remap.Add(patchVertices[i], i);
      Array.Copy(vertices, patchVertices[i] * 3, patchPoints, i * 3, 3);
    }

    List<int> patchFaces = new();
    for (int f = 0; f < faces.Length; f += 3) {
      if (!remap.ContainsKey(faces[f]) || !remap.ContainsKey(faces[f + 1]) ||
          !remap.ContainsKey(faces[f + 2])) {
        continue;
      }
      patchFaces.Add(remap[faces[f]]);
      patchFaces.Add(remap[faces[f + 1]]);
      patchFaces.Add(remap[faces[f + 2]]);
    }
    return Mesh(patchPoints, patchVertices.Length, patchFaces.ToArray(), patchFaces.Count / 3, 3);
  }

  public static double QuadPlanarity(double[] vertices, int[] face) {
    double[] a = Point(vertices, face[0]);
    double[] b = Point(vertices, face[1]);
    double[] c = Point(vertices, face[2]);
    double[] d = Point(vertices, face[3]);
    double[] diagonal13 = Subtract(c, a);
    double[] diagonal24 = Subtract(d, b);
    double[] cross = Cross(diagonal13, diagonal24);
    double denominator = Norm(cross) * (Norm(diagonal13) + Norm(diagonal24)) / 2;
    if (Math.Abs(denominator) < 1e-8) {
      return 0;
    }
    return Dot(cross, Subtract(b, a)) / denominator;
  }

  public static double[] Point(double[] vertices, int index) =>
      new[] { vertices[3 * index], vertices[3 * index + 1], vertices[3 * index + 2] };

  public static double[] Subtract(double[] a, double[] b) =>
      new[] { a[0] - b[0], a[1] - b[1], a[2] - b[2] };

  public static double[] Cross(double[] a, double[] b) =>
      new[] { a[1] * b[2] - a[2] * b[1], a[2] * b[0] - a[0] * b[2],
              a[0] * b[1] - a[1] * b[0] };

  public static double Dot(double[] a, double[] b) => a[0] * b[0] + a[1] * b[1] + a[2] * b[2];

  public static double Norm(double[] a) => Math.Sqrt(Dot(a, a));
}
