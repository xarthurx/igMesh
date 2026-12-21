#nullable enable

using System;
using System.Linq;
using Gsp;
using IgMeshTrial;
using Xunit;

namespace IgMesh.Tests;

public class NormalTests {
  private static readonly double Diagonal = 1.0 / Math.Sqrt(2.0);

  [Fact]
  public void VertexNormalsUseAreaWeightingOnTheTriangulatedPyramid() {
    Bundle output = GspCase.Call(
        "igmesh.vertex_normals", "mixed_pyramid",
        MeshFixtures.MixedSquarePyramidTriangles());
    double[] normals = output.GetDoubles("normals", 3);

    Assert.Equal(5, normals.Length / 3);
    AssertVector(normals, 0, -1.0 / Math.Sqrt(6.0), -1.0 / Math.Sqrt(6.0), -2.0 / Math.Sqrt(6.0));
    AssertVector(normals, 4, 0, 0, 1);
    for (int row = 0; row < normals.Length / 3; row++) {
      Assert.Equal(1.0, Norm(normals, row), 12);
    }
    Assert.Empty(output.Warnings);
  }

  [Fact]
  public void VertexNormalsMarkVerticesWithOnlyZeroAreaFacesUndefined() {
    // The last triangle is exactly collinear, so this case checks an exact degeneracy.
    Bundle output = GspCase.Call(
        "igmesh.vertex_normals", "degenerate_triangle",
        MeshFixtures.MixedSquarePyramidTrianglesWithDegenerateTriangle(), stable: false);
    double[] normals = output.GetDoubles("normals", 3);

    Assert.Equal(6, normals.Length / 3);
    Assert.All(normals.Skip(15), value => Assert.True(double.IsNaN(value)));
    Assert.Equal(new[] {
      "vertex_normals: 1 vertex normal is undefined because no incident triangle has nonzero area."
    }, output.Warnings);
  }

  [Fact]
  public void VertexNormalsMarkAnUnusedFiniteVertexUndefined() {
    Bundle output = GspCase.Call(
        "igmesh.vertex_normals", "unused_vertex",
        MeshFixtures.MixedSquarePyramidTrianglesWithUnusedVertex());
    double[] normals = output.GetDoubles("normals", 3);

    Assert.Equal(6, normals.Length / 3);
    AssertVector(normals, 4, 0, 0, 1);
    Assert.All(normals.Skip(15), value => Assert.True(double.IsNaN(value)));
    Assert.Equal(new[] {
      "vertex_normals: 1 vertex normal is undefined because no incident triangle has nonzero area."
    }, output.Warnings);
  }

  [Fact]
  public void NormalFunctionsKeepLocalGeometryNearTheSupportedCoordinateLimit() {
    Bundle disconnected = MeshFixtures.TwoScaleDisconnectedTriangles();
    Bundle vertexOutput = GspCase.Call(
        "igmesh.vertex_normals", "two_scale_components", disconnected);
    Assert.All(vertexOutput.GetDoubles("normals", 3),
        value => Assert.True(double.IsFinite(value)));
    for (int vertex = 0; vertex < 6; vertex++) {
      AssertVector(vertexOutput.GetDoubles("normals", 3), vertex, 0, 0, 1);
    }
    Assert.Empty(vertexOutput.Warnings);

    Bundle cornerOutput = GspCase.Call(
        "igmesh.corner_normals", "two_scale_components",
        disconnected.Add("threshold", 0.0));
    for (int corner = 0; corner < 3; corner++) {
      double[] values = cornerOutput.GetDoubles($"corner{corner}", 3);
      Assert.Equal(2, values.Length / 3);
      AssertVector(values, 0, 0, 0, 1);
      AssertVector(values, 1, 0, 0, 1);
    }
    Assert.Empty(cornerOutput.Warnings);

    Bundle edgeOutput = GspCase.Call(
        "igmesh.edge_normals", "two_scale_components",
        MeshFixtures.TwoScaleDisconnectedTriangles().Add("weighting", 1));
    double[] edgeNormals = edgeOutput.GetDoubles("edge_normals", 3);
    Assert.Equal(6, edgeNormals.Length / 3);
    for (int edge = 0; edge < 6; edge++) {
      AssertVector(edgeNormals, edge, 0, 0, 1);
    }
    Assert.Empty(edgeOutput.Warnings);

    Bundle shared = MeshFixtures.TwoScaleTrianglesSharingVertex();
    Bundle sharedFaceOutput = GspCase.Call(
        "igmesh.face_normals", "two_scale_shared_vertex", shared);
    double[] sharedFaceNormals = sharedFaceOutput.GetDoubles("normals", 3);
    AssertVector(sharedFaceNormals, 0, 0, 0, 1);
    AssertVector(sharedFaceNormals, 1, 0, 1, 0);
    Assert.Empty(sharedFaceOutput.Warnings);

    Bundle sharedVertexOutput = GspCase.Call(
        "igmesh.vertex_normals", "two_scale_shared_vertex", shared);
    double[] sharedVertexNormals = sharedVertexOutput.GetDoubles("normals", 3);
    AssertVector(sharedVertexNormals, 0, 0, 1, 0);
    AssertVector(sharedVertexNormals, 1, 0, 0, 1);
    AssertVector(sharedVertexNormals, 2, 0, 0, 1);
    AssertVector(sharedVertexNormals, 3, 0, 1, 0);
    AssertVector(sharedVertexNormals, 4, 0, 1, 0);
    Assert.Empty(sharedVertexOutput.Warnings);

    Bundle sharedCorners = GspCase.Call(
        "igmesh.corner_normals", "two_scale_shared_vertex",
        MeshFixtures.TwoScaleTrianglesSharingVertex().Add("threshold", 10.0));
    for (int corner = 0; corner < 3; corner++) {
      double[] values = sharedCorners.GetDoubles($"corner{corner}", 3);
      Assert.Equal(2, values.Length / 3);
      AssertVector(values, 0, 0, 0, 1);
      AssertVector(values, 1, 0, 1, 0);
    }
    Assert.Empty(sharedCorners.Warnings);

    Bundle sharedEdges = GspCase.Call(
        "igmesh.edge_normals", "two_scale_shared_vertex",
        MeshFixtures.TwoScaleTrianglesSharingVertex().Add("weighting", 1));
    int[] edges = sharedEdges.GetInts("edges", 2);
    double[] sharedEdgeNormals = sharedEdges.GetDoubles("edge_normals", 3);
    Assert.Equal(6, sharedEdgeNormals.Length / 3);
    for (int edge = 0; edge < edges.Length / 2; edge++) {
      if (edges[2 * edge] <= 2 && edges[2 * edge + 1] <= 2) {
        AssertVector(sharedEdgeNormals, edge, 0, 0, 1);
      } else {
        AssertVector(sharedEdgeNormals, edge, 0, 1, 0);
      }
    }
    Assert.Empty(sharedEdges.Warnings);
  }

  [Fact]
  public void FaceNormalsReturnOneNormalForEachMixedInputFace() {
    Bundle output = GspCase.Call(
        "igmesh.face_normals", "mixed_pyramid", MeshFixtures.MixedSquarePyramid());
    double[] normals = output.GetDoubles("normals", 3);
    double[,] expected = {
      { 0, 0, -1 },
      { 0, -Diagonal, Diagonal }, { Diagonal, 0, Diagonal },
      { 0, Diagonal, Diagonal }, { -Diagonal, 0, Diagonal }
    };

    Assert.Equal(5, normals.Length / 3);
    for (int row = 0; row < expected.GetLength(0); row++) {
      AssertVector(normals, row, expected[row, 0], expected[row, 1], expected[row, 2]);
    }
    Assert.Empty(output.Warnings);
  }

  [Fact]
  public void FaceNormalsMarkAZeroAreaTriangleUndefined() {
    // The last face is exactly collinear, so this case checks an exact degeneracy.
    Bundle output = GspCase.Call(
        "igmesh.face_normals", "degenerate_triangle",
        MeshFixtures.MixedSquarePyramidWithDegenerateTriangle(), stable: false);
    double[] normals = output.GetDoubles("normals", 3);

    Assert.Equal(6, normals.Length / 3);
    Assert.All(normals.Skip(15), value => Assert.True(double.IsNaN(value)));
    Assert.Equal(new[] {
      "face_normals: 1 face normal is undefined because the input face has zero area."
    }, output.Warnings);
  }

  [Fact]
  public void FaceNormalsKeepUnitNormalsAtTheSupportedCoordinateScale() {
    Bundle output = GspCase.Call(
        "igmesh.face_normals", "two_scale_components",
        MeshFixtures.TwoScaleDisconnectedTriangles());
    double[] normals = output.GetDoubles("normals", 3);

    Assert.Equal(2, normals.Length / 3);
    AssertVector(normals, 0, 0, 0, 1);
    AssertVector(normals, 1, 0, 0, 1);
    Assert.Empty(output.Warnings);
  }

  [Fact]
  public void CornerOutputsMatchEachTriangleNormalAtZeroThreshold() {
    Bundle mesh = MeshFixtures.MixedSquarePyramidTriangles();
    Bundle input = mesh.Add("threshold", 0.0);
    Bundle output = GspCase.Call("igmesh.corner_normals", "zero_threshold", input);
    double[] faceNormals = GspCase.Call(
        "igmesh.face_normals", "triangulated_pyramid",
        MeshFixtures.MixedSquarePyramidTriangles())
        .GetDoubles("normals", 3);

    for (int corner = 0; corner < 3; corner++) {
      double[] values = output.GetDoubles($"corner{corner}", 3);
      Assert.Equal(6, values.Length / 3);
      for (int face = 0; face < 6; face++) {
        AssertVector(values, face, faceNormals[3 * face],
                     faceNormals[3 * face + 1], faceNormals[3 * face + 2]);
      }
    }
    Assert.Empty(output.Warnings);
  }

  [Fact]
  public void CornerNormalsUseTheV1DefaultWhenThresholdIsAbsent() {
    Bundle output = GspCase.Call(
        "igmesh.corner_normals", "default_threshold",
        MeshFixtures.MixedSquarePyramidTriangles());

    for (int corner = 0; corner < 3; corner++) {
      double[] values = output.GetDoubles($"corner{corner}", 3);
      Assert.Equal(6, values.Length / 3);
      Assert.All(values, value => Assert.True(double.IsFinite(value)));
    }
    Assert.Empty(output.Warnings);
  }

  [Fact]
  public void CornerNormalsAt180DegreesKeepExactlyOppositeFacesSplit() {
    Bundle input = MeshFixtures.Mesh(
        new double[] { 0, 0, 0, 1, 0, 0, 1, 1, 0, 0, 1, 0 }, 4,
        new[] { 0, 1, 2, 0, 2, 3, 0, 2, 1 }, 3, 3)
        .Add("threshold", 180.0);
    // Libigl uses dot > cos(threshold), so an exact opposite pair stays split at 180 degrees.
    Bundle output = GspCase.Call(
        "igmesh.corner_normals", "threshold_180_opposite_faces", input);

    for (int corner = 0; corner < 3; corner++) {
      double[] values = output.GetDoubles($"corner{corner}", 3);
      Assert.Equal(3, values.Length / 3);
      AssertVector(values, 0, 0, 0, 1);
      AssertVector(values, 1, 0, 0, 1);
      AssertVector(values, 2, 0, 0, -1);
    }
    Assert.Empty(output.Warnings);
  }

  [Fact]
  public void CornerNormalsMarkCornersOfAZeroAreaTriangleUndefined() {
    Bundle input = MeshFixtures.MixedSquarePyramidTrianglesWithDegenerateTriangle()
        .Add("threshold", 0.0);
    // The final triangle is exactly collinear, so this case checks an exact degeneracy.
    Bundle output = GspCase.Call(
        "igmesh.corner_normals", "degenerate_triangle", input, stable: false);

    for (int corner = 0; corner < 3; corner++) {
      double[] values = output.GetDoubles($"corner{corner}", 3);
      Assert.Equal(7, values.Length / 3);
      Assert.All(values.Skip(18), value => Assert.True(double.IsNaN(value)));
    }
    Assert.Equal(new[] {
      "corner_normals: 3 corner normals are undefined because its triangle has zero area."
    }, output.Warnings);
  }

  [Fact]
  public void EdgeMapPointsToTheOppositeCornerEdges() {
    Bundle input = MeshFixtures.MixedSquarePyramidTriangles().Add("weighting", 1);
    Bundle output = GspCase.Call("igmesh.edge_normals", "mixed_pyramid_area", input);
    double[] normals = output.GetDoubles("edge_normals", 3);
    int[] edges = output.GetInts("edges", 2);
    int[] edgeMap = output.GetInts("edge_map", 3);
    int[][] triangles = {
      new[] { 0, 3, 2 }, new[] { 0, 2, 1 },
      new[] { 0, 1, 4 }, new[] { 1, 2, 4 },
      new[] { 2, 3, 4 }, new[] { 3, 0, 4 }
    };

    Assert.Equal(9, edges.Length / 2);
    Assert.Equal(18, edgeMap.Length);
    Assert.Equal(edges.Length / 2, normals.Length / 3);
    for (int face = 0; face < triangles.Length; face++) {
      for (int corner = 0; corner < 3; corner++) {
        int edge = edgeMap[3 * face + corner];
        Assert.InRange(edge, 0, edges.Length / 2 - 1);
        int first = Math.Min(triangles[face][(corner + 1) % 3],
                             triangles[face][(corner + 2) % 3]);
        int second = Math.Max(triangles[face][(corner + 1) % 3],
                              triangles[face][(corner + 2) % 3]);
        Assert.Equal(first, edges[2 * edge]);
        Assert.Equal(second, edges[2 * edge + 1]);
      }
    }

    int diagonalEdge = Enumerable.Range(0, edges.Length / 2)
        .Single(index => edges[2 * index] == 0 && edges[2 * index + 1] == 2);
    AssertVector(normals, diagonalEdge, 0, 0, -1);
    Assert.Empty(output.Warnings);
  }

  [Fact]
  public void EdgeMapIsFlattenedCornerMajorForV1Component() {
    Bundle input = MeshFixtures.Mesh(
        new double[] { 0, 0, 0, 1, 0, 0, 1, 1, 0, 0, 1, 0 }, 4,
        new[] { 0, 1, 2, 0, 2, 3 }, 2, 3).Add("weighting", 1);
    Bundle output = GspCase.Call("igmesh.edge_normals", "two_triangles", input);
    int[] nativeMap = output.GetInts("edge_map", 3);

    Assert.Equal(new[] { 3, 1, 0, 4, 2, 1 }, nativeMap);
    Assert.Equal(new[] { 3, 4, 1, 2, 0, 1 }, EdgeMapLayout.ToV1Order(nativeMap));
  }

  [Fact]
  public void UniformEdgeWeightingMatchesTheUnweightedIncidentFaceNormals() {
    Bundle input = MeshFixtures.MixedSquarePyramidTriangles().Add("weighting", 0);
    Bundle output = GspCase.Call("igmesh.edge_normals", "mixed_pyramid_uniform", input);
    double[] normals = output.GetDoubles("edge_normals", 3);
    int[] edges = output.GetInts("edges", 2);
    int edge = Enumerable.Range(0, edges.Length / 2)
        .Single(index => edges[2 * index] == 0 && edges[2 * index + 1] == 1);
    double y = -Diagonal;
    double z = Diagonal - 1.0;
    double length = Math.Sqrt(y * y + z * z);

    AssertVector(normals, edge, 0, y / length, z / length);
    Assert.Empty(output.Warnings);
  }

  [Fact]
  public void EdgeNormalsDefaultToAreaWeighting() {
    Bundle mesh = MeshFixtures.MixedSquarePyramidTriangles();
    Bundle omitted = GspCase.Call("igmesh.edge_normals", "default_weighting", mesh);
    Bundle explicitArea = GspCase.Call(
        "igmesh.edge_normals", "explicit_area_weighting", mesh.Add("weighting", 1));

    Assert.Equal(explicitArea.GetDoubles("edge_normals", 3),
        omitted.GetDoubles("edge_normals", 3));
    Assert.Equal(explicitArea.GetInts("edges", 2), omitted.GetInts("edges", 2));
    Assert.Equal(explicitArea.GetInts("edge_map", 3), omitted.GetInts("edge_map", 3));
    Assert.Equal(explicitArea.Warnings, omitted.Warnings);
    Assert.Empty(omitted.Warnings);
  }

  [Fact]
  public void EdgeNormalsMarkEdgesWithOnlyZeroAreaFacesUndefined() {
    Bundle input = MeshFixtures.MixedSquarePyramidTrianglesWithDegenerateTriangle()
        .Add("weighting", 1);
    // The final triangle is exactly collinear, so this case checks an exact degeneracy.
    Bundle output = GspCase.Call(
        "igmesh.edge_normals", "degenerate_triangle", input, stable: false);
    double[] normals = output.GetDoubles("edge_normals", 3);
    int[] edges = output.GetInts("edges", 2);

    int undefinedEdges = 0;
    for (int edge = 0; edge < edges.Length / 2; edge++) {
      bool hasVertexFive = edges[2 * edge] == 5 || edges[2 * edge + 1] == 5;
      if (hasVertexFive) {
        undefinedEdges++;
        Assert.True(double.IsNaN(normals[3 * edge]));
        Assert.True(double.IsNaN(normals[3 * edge + 1]));
        Assert.True(double.IsNaN(normals[3 * edge + 2]));
      }
    }
    Assert.Equal(2, undefinedEdges);
    Assert.Equal(new[] {
      "edge_normals: 2 edge normals are undefined because no incident triangle has nonzero area."
    }, output.Warnings);
  }

  private static void AssertVector(double[] values, int row, double x, double y, double z) {
    Assert.Equal(x, values[3 * row], 12);
    Assert.Equal(y, values[3 * row + 1], 12);
    Assert.Equal(z, values[3 * row + 2], 12);
  }

  private static double Norm(double[] values, int row) {
    double x = values[3 * row];
    double y = values[3 * row + 1];
    double z = values[3 * row + 2];
    return Math.Sqrt(x * x + y * y + z * z);
  }
}
