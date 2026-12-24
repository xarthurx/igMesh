#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;
using Gsp;
using Xunit;

namespace IgMesh.Tests;

public class WindingSignTests {
  private const string SignedDistance = "igmesh.signed_distance";
  private const double WindingBoundaryTolerance = 1e-6;

  [Fact]
  public void ExactWindingSignsMatchDirectTriangleSums() {
    MeshData torus = CreateTorus(40, 40);
    MeshData largeTorus = CreateTorus(100, 200);
    MeshData nested = Combine(Scale(CreateOctahedron(), 2.0), CreateOctahedron());
    MeshData degenerate = AddDegenerateTriangles(torus);
    MeshData smallOctahedron = Scale(CreateOctahedron(), 1e-120);
    MeshData largeOctahedron = Scale(CreateOctahedron(), 1e120);

    (string Name, MeshData Mesh)[] cases = {
      ("torus_3200", torus),
      ("torus_40000", largeTorus),
      ("torus_unwelded", Unweld(torus)),
      ("height_grid_5000", CreateHeightGrid(50)),
      ("torus_twice", DuplicateFaces(torus)),
      ("torus_reversed", ReverseFaces(torus)),
      ("nested_octahedra", nested),
      ("torus_alternate_reversed", ReverseAlternateFaces(torus)),
      ("triangle_soup_3000", CreateTriangleSoup(3000, 721)),
      ("torus_degenerate_faces", degenerate),
      ("octahedron_1e-120", smallOctahedron),
      ("octahedron_1e120", largeOctahedron),
    };

    int seed = 9107;
    foreach ((string name, MeshData mesh) in cases) {
      double[] extraPoints = name.StartsWith("octahedron_", StringComparison.Ordinal)
          ? new[] { 0.0, 0.0, 0.0, 3.0 * mesh.Scale, 0.0, 0.0 }
          : name == "nested_octahedra" ? new[] { 0.0, 0.0, 0.0 } : Array.Empty<double>();
      double[] points = CreateQueries(mesh, seed++, extraPoints);
      if (name == "nested_octahedra") {
        Assert.Equal(2.0, ReferenceWinding(mesh, 0.0, 0.0, 0.0), 10);
      }
      CheckExactWindingSigns(name, mesh, points);
    }
  }

  [Fact]
  public void ParallelRowsMatchSinglePointCallsAndKeepWarningCounts() {
    MeshData mesh = CreateHeightGrid(50);
    double[] regularPoints = new double[1024 * 3];
    var random = new Random(711);
    for (int row = 0; row < regularPoints.Length / 3; row++) {
      regularPoints[3 * row] = -30.0 + 60.0 * random.NextDouble();
      regularPoints[3 * row + 1] = -30.0 + 60.0 * random.NextDouble();
      regularPoints[3 * row + 2] = -8.0 + 16.0 * random.NextDouble();
    }

    const int farPointCount = 20;
    double[] points = regularPoints.Concat(Enumerable.Repeat(1e308, farPointCount * 3)).ToArray();
    foreach (int signType in new[] { 0, 1, 3, 4 }) {
      Bundle many = Call(mesh, points, signType);
      string[] batchWarnings = ExpectedWarnings(signType, regularPoints.Length / 3, farPointCount);
      Assert.Equal(batchWarnings, many.Warnings);

      double[] manyDistance = many.GetDoubles("distance", 1);
      int[] manyFace = many.GetInts("face", 1);
      double[] manyClosest = many.GetDoubles("closest_point", 3);
      Assert.Equal(points.Length / 3, manyDistance.Length);
      Assert.Equal(manyDistance.Length, manyFace.Length);
      Assert.Equal(points.Length, manyClosest.Length);

      for (int row = 0; row < manyDistance.Length; row++) {
        double[] onePoint = { points[3 * row], points[3 * row + 1], points[3 * row + 2] };
        Bundle one = Call(mesh, onePoint, signType);
        Assert.Equal(ExpectedWarnings(signType, row < regularPoints.Length / 3 ? 1 : 0,
            row < regularPoints.Length / 3 ? 0 : 1), one.Warnings);

        Assert.Equal(BitConverter.DoubleToInt64Bits(manyDistance[row]),
            BitConverter.DoubleToInt64Bits(one.GetDoubles("distance", 1)[0]));
        Assert.Equal(manyFace[row], one.GetInts("face", 1)[0]);
        double[] oneClosest = one.GetDoubles("closest_point", 3);
        for (int axis = 0; axis < 3; axis++) {
          Assert.Equal(BitConverter.DoubleToInt64Bits(manyClosest[3 * row + axis]),
              BitConverter.DoubleToInt64Bits(oneClosest[axis]));
        }
      }
    }
  }

  [Fact]
  public void UnweldedOctahedronRecordsTheWindingSignCase() {
    MeshData octahedron = Unweld(CreateOctahedron());
    double[] points = { 0.0, 0.0, 0.0, 1.5, 0.0, 0.0 };
    Bundle input = Input(octahedron, points, 1);
    // The center has eight equally close faces, so the face and closest point can differ by platform.
    Bundle output = GspCase.Call(
        SignedDistance, "winding_sign_unwelded_octahedron", input,
        loose: new[] { "face", "closest_point" });

    double[] distance = output.GetDoubles("distance", 1);
    Assert.Equal(-1.0 / Math.Sqrt(3.0), distance[0], 12);
    Assert.Equal(0.5, distance[1], 12);
    Assert.InRange(output.GetInts("face", 1)[0], 0, 7);
    Assert.InRange(output.GetInts("face", 1)[1], 0, 7);
    double[] closest = output.GetDoubles("closest_point", 3);
    Assert.All(closest.Take(3), value => Assert.Equal(1.0 / 3.0, Math.Abs(value), 12));
    Assert.Equal(new[] { 1.0, 0.0, 0.0 }, closest.Skip(3).ToArray());
    Assert.Empty(output.Warnings);
  }

  private static void CheckExactWindingSigns(string name, MeshData mesh, double[] points) {
    int pointCount = points.Length / 3;
    Bundle unsigned = Call(mesh, points, 3);
    Bundle exactOne = Call(mesh, points, 1);
    Bundle exactTwo = Call(mesh, points, 2);
    double[] magnitude = unsigned.GetDoubles("distance", 1);
    double[] first = exactOne.GetDoubles("distance", 1);
    double[] second = exactTwo.GetDoubles("distance", 1);
    Assert.Equal(pointCount, magnitude.Length);
    Assert.Equal(pointCount, first.Length);
    Assert.Equal(pointCount, second.Length);
    string badRows = string.Join(", ", Enumerable.Range(0, pointCount)
        .Where(row => !double.IsFinite(magnitude[row]))
        .Select(row => $"{row}=({points[3 * row]:R},{points[3 * row + 1]:R},{points[3 * row + 2]:R})"));
    Assert.True(unsigned.Warnings.Count == 0,
        $"{name} type 3 warnings: {string.Join(" | ", unsigned.Warnings)}; bad rows {badRows}");
    Assert.True(exactOne.Warnings.Count == 0,
        $"{name} type 1 warnings: {string.Join(" | ", exactOne.Warnings)}");
    Assert.True(exactTwo.Warnings.Count == 0,
        $"{name} type 2 warnings: {string.Join(" | ", exactTwo.Warnings)}");

    int checkedSigns = 0;
    for (int row = 0; row < pointCount; row++) {
      long unsignedBits = BitConverter.DoubleToInt64Bits(magnitude[row]);
      Assert.Equal(unsignedBits, BitConverter.DoubleToInt64Bits(Math.Abs(first[row])));
      Assert.Equal(unsignedBits, BitConverter.DoubleToInt64Bits(Math.Abs(second[row])));

      double winding = ReferenceWinding(mesh, points[3 * row], points[3 * row + 1], points[3 * row + 2]);
      if (Math.Abs(Math.Abs(winding) - 0.5) < WindingBoundaryTolerance) {
        continue;
      }
      double expected = Math.Abs(winding) > 0.5 ? -1.0 : 1.0;
      Assert.Equal(expected, first[row] < 0.0 ? -1.0 : 1.0);
      Assert.Equal(expected, second[row] < 0.0 ? -1.0 : 1.0);
      checkedSigns++;
    }

    Assert.True(checkedSigns >= 300, $"{name} had only {checkedSigns} stable reference signs.");
  }

  private static string[] ExpectedWarnings(int signType, int validPointCount, int farPointCount) {
    var warnings = new List<string>();
    if (farPointCount > 0) {
      warnings.Add($"signed_distance: {farPointCount} distance values are undefined because the nearest-point result was non-finite.");
      string faceText = farPointCount == 1 ? "face index is" : "face indices are";
      warnings.Add($"signed_distance: {farPointCount} {faceText} undefined because the nearest-point search returned no face.");
      warnings.Add($"signed_distance: {farPointCount} closest points are undefined because the nearest-point result was non-finite.");
    }
    if (signType == 0 && validPointCount > 0) {
      warnings.Add($"signed_distance: {validPointCount} signed distance values are undefined because pseudonormal sign requires a closed, consistently oriented manifold.");
    }
    return warnings.ToArray();
  }

  private static double ReferenceWinding(MeshData mesh, double px, double py, double pz) {
    double qx = (px - mesh.Center[0]) / mesh.Scale;
    double qy = (py - mesh.Center[1]) / mesh.Scale;
    double qz = (pz - mesh.Center[2]) / mesh.Scale;
    double winding = 0.0;
    for (int face = 0; face < mesh.Faces.Length / 3; face++) {
      int aIndex = mesh.Faces[3 * face];
      int bIndex = mesh.Faces[3 * face + 1];
      int cIndex = mesh.Faces[3 * face + 2];
      double ax = mesh.NormalizedVertices[3 * aIndex] - qx;
      double ay = mesh.NormalizedVertices[3 * aIndex + 1] - qy;
      double az = mesh.NormalizedVertices[3 * aIndex + 2] - qz;
      double bx = mesh.NormalizedVertices[3 * bIndex] - qx;
      double by = mesh.NormalizedVertices[3 * bIndex + 1] - qy;
      double bz = mesh.NormalizedVertices[3 * bIndex + 2] - qz;
      double cx = mesh.NormalizedVertices[3 * cIndex] - qx;
      double cy = mesh.NormalizedVertices[3 * cIndex + 1] - qy;
      double cz = mesh.NormalizedVertices[3 * cIndex + 2] - qz;

      double lengthA = Math.Sqrt(ax * ax + ay * ay + az * az);
      double lengthB = Math.Sqrt(bx * bx + by * by + bz * bz);
      double lengthC = Math.Sqrt(cx * cx + cy * cy + cz * cz);
      double dotAB = ax * bx + ay * by + az * bz;
      double dotBC = bx * cx + by * cy + bz * cz;
      double dotCA = cx * ax + cy * ay + cz * az;
      double determinant = ax * (by * cz - bz * cy) +
          ay * (bz * cx - bx * cz) + az * (bx * cy - by * cx);
      double denominator = lengthA * lengthB * lengthC + dotAB * lengthC +
          dotBC * lengthA + dotCA * lengthB;
      winding += Math.Atan2(determinant, denominator) / (2.0 * Math.PI);
    }
    return winding;
  }

  private static double[] CreateQueries(MeshData mesh, int seed, double[] extraPoints) {
    double[] minimum = { double.PositiveInfinity, double.PositiveInfinity, double.PositiveInfinity };
    double[] maximum = { double.NegativeInfinity, double.NegativeInfinity, double.NegativeInfinity };
    for (int vertex = 0; vertex < mesh.Vertices.Length / 3; vertex++) {
      for (int axis = 0; axis < 3; axis++) {
        double value = mesh.Vertices[3 * vertex + axis];
        minimum[axis] = Math.Min(minimum[axis], value);
        maximum[axis] = Math.Max(maximum[axis], value);
      }
    }
    double[] center = new double[3];
    double[] span = new double[3];
    double size = 0.0;
    for (int axis = 0; axis < 3; axis++) {
      span[axis] = maximum[axis] - minimum[axis];
      center[axis] = minimum[axis] + 0.5 * span[axis];
      size = Math.Max(size, span[axis]);
    }
    if (size == 0.0) {
      size = 1.0;
    }

    var points = new List<double>(3 * (300 + 50 + extraPoints.Length / 3 + 200));
    var random = new Random(seed);
    for (int index = 0; index < 300; index++) {
      for (int axis = 0; axis < 3; axis++) {
        double axisSpan = span[axis] > 0.0 ? span[axis] : size;
        points.Add(center[axis] - 0.25 * axisSpan + 1.5 * axisSpan * random.NextDouble());
      }
    }
    for (int index = 0; index < 50; index++) {
      double x = 2.0 * random.NextDouble() - 1.0;
      double y = 2.0 * random.NextDouble() - 1.0;
      double z = 2.0 * random.NextDouble() - 1.0;
      double length = Math.Sqrt(x * x + y * y + z * z);
      if (length == 0.0) {
        x = 1.0;
        length = 1.0;
      }
      points.Add(center[0] + 5.0 * size * x / length);
      points.Add(center[1] + 5.0 * size * y / length);
      points.Add(center[2] + 5.0 * size * z / length);
    }

    if (mesh.Closed) {
      MeshData source = mesh.NormalSource ?? mesh;
      for (int sample = 0; sample < 100; sample++) {
        int face = sample * (source.Faces.Length / 3) / 100;
        int aIndex = source.Faces[3 * face];
        int bIndex = source.Faces[3 * face + 1];
        int cIndex = source.Faces[3 * face + 2];
        double ax = source.NormalizedVertices[3 * aIndex];
        double ay = source.NormalizedVertices[3 * aIndex + 1];
        double az = source.NormalizedVertices[3 * aIndex + 2];
        double bx = source.NormalizedVertices[3 * bIndex];
        double by = source.NormalizedVertices[3 * bIndex + 1];
        double bz = source.NormalizedVertices[3 * bIndex + 2];
        double cx = source.NormalizedVertices[3 * cIndex];
        double cy = source.NormalizedVertices[3 * cIndex + 1];
        double cz = source.NormalizedVertices[3 * cIndex + 2];
        double firstX = bx - ax;
        double firstY = by - ay;
        double firstZ = bz - az;
        double secondX = cx - ax;
        double secondY = cy - ay;
        double secondZ = cz - az;
        double normalX = firstY * secondZ - firstZ * secondY;
        double normalY = firstZ * secondX - firstX * secondZ;
        double normalZ = firstX * secondY - firstY * secondX;
        double normalLength = Math.Sqrt(normalX * normalX + normalY * normalY + normalZ * normalZ);
        if (normalLength == 0.0) {
          continue;
        }
        double centroidX = source.Center[0] + source.Scale * (ax + bx + cx) / 3.0;
        double centroidY = source.Center[1] + source.Scale * (ay + by + cy) / 3.0;
        double centroidZ = source.Center[2] + source.Scale * (az + bz + cz) / 3.0;
        double offset = 1e-3 * source.Scale / normalLength;
        for (int side = -1; side <= 1; side += 2) {
          points.Add(centroidX + side * offset * normalX);
          points.Add(centroidY + side * offset * normalY);
          points.Add(centroidZ + side * offset * normalZ);
        }
      }
    }
    points.AddRange(extraPoints);
    return points.ToArray();
  }

  private static Bundle Call(MeshData mesh, double[] points, int signType) =>
      Native.Call(SignedDistance, Input(mesh, points, signType));

  private static Bundle Input(MeshData mesh, double[] points, int signType) =>
      new Bundle()
          .Add("V", mesh.Vertices, mesh.Vertices.Length / 3, 3)
          .Add("F", mesh.Faces, mesh.Faces.Length / 3, 3)
          .Add("P", points, points.Length / 3, 3)
          .Add("sign_type", signType);

  private static MeshData CreateTorus(int aroundCount, int tubeCount) {
    const double majorRadius = 3.0;
    const double minorRadius = 1.0;
    int vertexCount = aroundCount * tubeCount;
    double[] vertices = new double[3 * vertexCount];
    for (int around = 0; around < aroundCount; around++) {
      double theta = 2.0 * Math.PI * around / aroundCount;
      for (int tube = 0; tube < tubeCount; tube++) {
        double phi = 2.0 * Math.PI * tube / tubeCount;
        double ring = majorRadius + minorRadius * Math.Cos(phi);
        int vertex = around * tubeCount + tube;
        vertices[3 * vertex] = ring * Math.Cos(theta);
        vertices[3 * vertex + 1] = ring * Math.Sin(theta);
        vertices[3 * vertex + 2] = minorRadius * Math.Sin(phi);
      }
    }

    int[] faces = new int[6 * vertexCount];
    int next = 0;
    for (int around = 0; around < aroundCount; around++) {
      int nextAround = (around + 1) % aroundCount;
      for (int tube = 0; tube < tubeCount; tube++) {
        int nextTube = (tube + 1) % tubeCount;
        int a = around * tubeCount + tube;
        int b = nextAround * tubeCount + tube;
        int c = nextAround * tubeCount + nextTube;
        int d = around * tubeCount + nextTube;
        faces[next++] = a;
        faces[next++] = b;
        faces[next++] = c;
        faces[next++] = a;
        faces[next++] = c;
        faces[next++] = d;
      }
    }
    return new MeshData(vertices, faces, true);
  }

  private static MeshData CreateHeightGrid(int cells) {
    int side = cells + 1;
    double[] vertices = new double[3 * side * side];
    for (int y = 0; y <= cells; y++) {
      for (int x = 0; x <= cells; x++) {
        int vertex = y * side + x;
        double px = x - 0.5 * cells;
        double py = y - 0.5 * cells;
        vertices[3 * vertex] = px;
        vertices[3 * vertex + 1] = py;
        vertices[3 * vertex + 2] = 0.3 * Math.Sin(0.17 * px) * Math.Cos(0.13 * py);
      }
    }
    int[] faces = new int[6 * cells * cells];
    int next = 0;
    for (int y = 0; y < cells; y++) {
      for (int x = 0; x < cells; x++) {
        int a = y * side + x;
        int b = a + 1;
        int d = a + side;
        int c = d + 1;
        faces[next++] = a;
        faces[next++] = b;
        faces[next++] = c;
        faces[next++] = a;
        faces[next++] = c;
        faces[next++] = d;
      }
    }
    return new MeshData(vertices, faces, false);
  }

  private static MeshData CreateTriangleSoup(int triangleCount, int seed) {
    var random = new Random(seed);
    double[] vertices = new double[9 * triangleCount];
    int[] faces = new int[3 * triangleCount];
    for (int triangle = 0; triangle < triangleCount; triangle++) {
      double x = -4.0 + 8.0 * random.NextDouble();
      double y = -4.0 + 8.0 * random.NextDouble();
      double z = -4.0 + 8.0 * random.NextDouble();
      double firstLength = 0.05 + 0.2 * random.NextDouble();
      double secondLength = 0.05 + 0.2 * random.NextDouble();
      int vertex = 3 * triangle;
      vertices[9 * triangle] = x;
      vertices[9 * triangle + 1] = y;
      vertices[9 * triangle + 2] = z;
      vertices[9 * triangle + 3] = x + firstLength;
      vertices[9 * triangle + 4] = y;
      vertices[9 * triangle + 5] = z;
      vertices[9 * triangle + 6] = x;
      vertices[9 * triangle + 7] = y + secondLength;
      vertices[9 * triangle + 8] = z + 0.03 * random.NextDouble();
      faces[3 * triangle] = vertex;
      faces[3 * triangle + 1] = vertex + 1;
      faces[3 * triangle + 2] = vertex + 2;
      if (random.Next(2) == 1) {
        (faces[3 * triangle + 1], faces[3 * triangle + 2]) =
            (faces[3 * triangle + 2], faces[3 * triangle + 1]);
      }
    }
    return new MeshData(vertices, faces, false);
  }

  private static MeshData CreateOctahedron() {
    Bundle source = MeshFixtures.Octahedron();
    return new MeshData(source.GetDoubles("V", 3), source.GetInts("F", 3), true);
  }

  private static MeshData Scale(MeshData mesh, double scale) {
    double[] vertices = (double[])mesh.Vertices.Clone();
    for (int index = 0; index < vertices.Length; index++) {
      vertices[index] *= scale;
    }
    return new MeshData(vertices, (int[])mesh.Faces.Clone(), mesh.Closed);
  }

  private static MeshData Combine(MeshData first, MeshData second) {
    double[] vertices = first.Vertices.Concat(second.Vertices).ToArray();
    int[] faces = new int[first.Faces.Length + second.Faces.Length];
    Array.Copy(first.Faces, faces, first.Faces.Length);
    int vertexOffset = first.Vertices.Length / 3;
    for (int index = 0; index < second.Faces.Length; index++) {
      faces[first.Faces.Length + index] = second.Faces[index] + vertexOffset;
    }
    return new MeshData(vertices, faces, first.Closed && second.Closed);
  }

  private static MeshData Unweld(MeshData mesh) {
    double[] vertices = new double[mesh.Faces.Length * 3];
    int[] faces = new int[mesh.Faces.Length];
    for (int index = 0; index < mesh.Faces.Length; index++) {
      int sourceVertex = mesh.Faces[index];
      faces[index] = index;
      Array.Copy(mesh.Vertices, 3 * sourceVertex, vertices, 3 * index, 3);
    }
    return new MeshData(vertices, faces, mesh.Closed);
  }

  private static MeshData DuplicateFaces(MeshData mesh) =>
      new MeshData(mesh.Vertices, mesh.Faces.Concat(mesh.Faces).ToArray(), mesh.Closed);

  private static MeshData ReverseFaces(MeshData mesh) {
    int[] faces = (int[])mesh.Faces.Clone();
    for (int face = 0; face < faces.Length / 3; face++) {
      (faces[3 * face + 1], faces[3 * face + 2]) = (faces[3 * face + 2], faces[3 * face + 1]);
    }
    return new MeshData(mesh.Vertices, faces, mesh.Closed);
  }

  private static MeshData ReverseAlternateFaces(MeshData mesh) {
    int[] faces = (int[])mesh.Faces.Clone();
    for (int face = 1; face < faces.Length / 3; face += 2) {
      (faces[3 * face + 1], faces[3 * face + 2]) = (faces[3 * face + 2], faces[3 * face + 1]);
    }
    return new MeshData(mesh.Vertices, faces, mesh.Closed);
  }

  private static MeshData AddDegenerateTriangles(MeshData mesh) {
    double[] vertices = mesh.Vertices.Concat(new[] {
      0.0, 0.0, 0.0,
      0.5, 0.0, 0.0,
      1.0, 0.0, 0.0,
    }).ToArray();
    int[] faces = mesh.Faces.Concat(new[] {
      mesh.Vertices.Length / 3, mesh.Vertices.Length / 3 + 1, mesh.Vertices.Length / 3 + 2,
      0, 0, 1,
    }).ToArray();
    return new MeshData(vertices, faces, true, mesh);
  }

  private sealed class MeshData {
    public MeshData(double[] vertices, int[] faces, bool closed, MeshData? normalSource = null) {
      Vertices = vertices;
      Faces = faces;
      Closed = closed;
      NormalSource = normalSource;
      Center = new double[3];
      double[] minimum = { double.PositiveInfinity, double.PositiveInfinity, double.PositiveInfinity };
      double[] maximum = { double.NegativeInfinity, double.NegativeInfinity, double.NegativeInfinity };
      for (int vertex = 0; vertex < vertices.Length / 3; vertex++) {
        for (int axis = 0; axis < 3; axis++) {
          double value = vertices[3 * vertex + axis];
          minimum[axis] = Math.Min(minimum[axis], value);
          maximum[axis] = Math.Max(maximum[axis], value);
        }
      }
      Scale = 0.0;
      for (int axis = 0; axis < 3; axis++) {
        double span = maximum[axis] - minimum[axis];
        Center[axis] = minimum[axis] + 0.5 * span;
        Scale = Math.Max(Scale, span);
      }
      if (Scale == 0.0) {
        Scale = 1.0;
      }
      NormalizedVertices = new double[vertices.Length];
      for (int vertex = 0; vertex < vertices.Length / 3; vertex++) {
        for (int axis = 0; axis < 3; axis++) {
          NormalizedVertices[3 * vertex + axis] =
              (vertices[3 * vertex + axis] - Center[axis]) / Scale;
        }
      }
    }

    public double[] Vertices { get; }
    public int[] Faces { get; }
    public bool Closed { get; }
    public MeshData? NormalSource { get; }
    public double[] Center { get; }
    public double Scale { get; }
    public double[] NormalizedVertices { get; }
  }
}
