#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;
using Gsp;
using Xunit;

namespace IgMesh.Tests;

public class QuadTests {
  [Fact]
  public void PlanarityIsZeroForAPlanarQuad() {
    Bundle input = MeshFixtures.Mesh(
        new double[] { 0, 0, 0, 1, 0, 0, 1, 1, 0, 0, 1, 0 }, 4,
        new[] { 0, 1, 2, 3 }, 1, 4);
    Bundle output = GspCase.Call("igmesh.quad_planarity", "planar_square", input);
    Assert.Equal(0, output.GetDoubles("planarity", 1)[0], 12);
  }

  [Fact]
  public void PlanarityMatchesTheNormalizedDiagonalFormula() {
    Bundle input = MeshFixtures.Mesh(
        new double[] { 0, 0, 0, 1, 0, 0, 1, 1, 1, 0, 1, 0 }, 4,
        new[] { 0, 1, 2, 3 }, 1, 4);
    Bundle output = GspCase.Call("igmesh.quad_planarity", "warped_quad", input);
    double expected = MeshFixtures.QuadPlanarity(input.GetDoubles("V", 3), input.GetInts("F", 4));
    Assert.Equal(expected, output.GetDoubles("planarity", 1)[0], 12);
    Assert.True(Math.Abs(expected) > 0.1);
  }

  [Fact]
  public void PlanarityIsInvariantForAWarpedQuadScaledByOneTenThousandth() {
    const double scale = 1e-4;
    double[] unitVertices = { 0, 0, 0, 1, 0, 0, 1, 1, 1, 0, 1, 0 };
    double[] vertices = unitVertices.Select(value => value * scale).ToArray();
    int[] faces = { 0, 1, 2, 3 };
    Bundle input = MeshFixtures.Mesh(vertices, 4, faces, 1, 4);
    Bundle output = GspCase.Call("igmesh.quad_planarity", "small_warped_quad", input);

    double expected = MeshFixtures.QuadPlanarity(unitVertices, faces);
    Assert.Equal(expected, output.GetDoubles("planarity", 1)[0], 12);
    Assert.True(Math.Abs(expected) > 0.1);
    Assert.Empty(output.Warnings);
  }

  [Fact]
  public void PlanarityKeepsSmallGeometryWithALargeOffset() {
    Bundle input = MeshFixtures.Mesh(
        new double[] {
          1e308, 0, 0, 1e308, 0, 1e-100,
          1e308, 1e-100, 1e-100, 1e308, 1e-100, 0
        }, 4, new[] { 0, 1, 2, 3 }, 1, 4);
    Bundle output = GspCase.Call(
        "igmesh.quad_planarity", "small_quad_large_x_offset", input);

    Assert.Equal(0, output.GetDoubles("planarity", 1)[0], 12);
    Assert.Empty(output.Warnings);
  }

  [Fact]
  public void PlanarityKeepsSmallNonzeroDiagonalCrosses() {
    const double epsilon = 1e-10;
    Bundle input = MeshFixtures.Mesh(
        new double[] {
          0, 0, 0, 0, 0, 1,
          1, 0, 0, 1, epsilon, 1
        }, 4, new[] { 0, 1, 2, 3 }, 1, 4);
    Bundle output = GspCase.Call(
        "igmesh.quad_planarity", "near_parallel_diagonals", input);

    Assert.InRange(Math.Abs(output.GetDoubles("planarity", 1)[0] - 1), 0, 1e-12);
    Assert.Empty(output.Warnings);
  }

  [Fact]
  public void TriangleStoredAsAQuadHasZeroPlanarity() {
    Bundle input = MeshFixtures.Mesh(
        new double[] { 0, 0, 0, 1, 0, 0, 0, 1, 0 }, 3,
        new[] { 0, 1, 2, 2 }, 1, 4);
    Bundle output = GspCase.Call("igmesh.quad_planarity", "triangle_in_quad", input);
    Assert.Equal(0, output.GetDoubles("planarity", 1)[0], 12);
  }

  [Fact]
  public void TriangleWithLargeCoordinatesHasExactZeroPlanarity() {
    const double n = 134217728.0;
    Bundle input = MeshFixtures.Mesh(
        new double[] { 0, 0, 0, -n - 1, -n - 2, -n - 5, n, n + 1, n + 4 }, 3,
        new[] { 0, 1, 2, 2 }, 1, 4);
    Bundle output = GspCase.Call(
        "igmesh.quad_planarity", "large_triangle_in_quad", input);
    Assert.Equal(0, output.GetDoubles("planarity", 1)[0]);
  }

  [Fact]
  public void AQuadWithAllPointsAtOnePositionHasUndefinedPlanarity() {
    Bundle input = MeshFixtures.Mesh(
        new double[] { 2, 3, 4, 2, 3, 4, 2, 3, 4, 2, 3, 4 }, 4,
        new[] { 0, 1, 2, 3 }, 1, 4);
    // All four identical positions form an exact zero-size quad.
    Bundle output = GspCase.Call(
        "igmesh.quad_planarity", "all_points_same", input, stable: false);
    Assert.True(double.IsNaN(output.GetDoubles("planarity", 1)[0]));
    Assert.Equal(new[] {
      "quad_planarity: 1 quad has no defined planarity because all four points share one position."
    }, output.Warnings);
  }

  [Fact]
  public void LargeCoordinatesKeepFinitePlanarity() {
    const double extent = 1e160;
    Bundle input = MeshFixtures.Mesh(
        new double[] {
          0, 0, 0, extent, 0, 0,
          extent, extent, extent, 0, extent, 0
        }, 4, new[] { 0, 1, 2, 3 }, 1, 4);
    Bundle output = GspCase.Call("igmesh.quad_planarity", "large_warped_quad", input);
    Assert.True(double.IsFinite(output.GetDoubles("planarity", 1)[0]));
    Assert.Equal(MeshFixtures.QuadPlanarity(
        new double[] { 0, 0, 0, 1, 0, 0, 1, 1, 1, 0, 1, 0 },
        new[] { 0, 1, 2, 3 }), output.GetDoubles("planarity", 1)[0], 12);
    Assert.Empty(output.Warnings);
  }

  [Fact]
  public void PlanarityReturnsAnEmptyArrayForNoFaces() {
    Bundle input = MeshFixtures.Mesh(
        new double[] { 0, 0, 0 }, 1, Array.Empty<int>(), 0, 4);
    Bundle output = GspCase.Call("igmesh.quad_planarity", "empty_faces", input);
    Assert.Empty(output.GetDoubles("planarity", 1));
  }

  [Fact]
  public void PlanarityRequiresFourFaceColumns() {
    Bundle input = MeshFixtures.Mesh(
        new double[] { 0, 0, 0, 1, 0, 0, 0, 1, 0 }, 3,
        new[] { 0, 1, 2 }, 1, 3);
    GspException error = GspCase.CallExpectError(
        "igmesh.quad_planarity", "triangle_face_columns", input, "must have 4 columns");
    Assert.Equal(GspStatus.BadInput, error.Status);
  }

  [Fact]
  public void PlanarizationDecreasesEachQuadPlanarityAndKeepsFaces() {
    Bundle input = MeshFixtures.WarpedQuadGrid().Add("max_iterations", 100).Add("threshold", 0.005);
    Bundle output = GspCase.Call("igmesh.planarize_quads", "warped_quad_grid", input);
    double[] originalVertices = input.GetDoubles("V", 3);
    int[] faces = input.GetInts("F", 4);
    double[] planarizedVertices = output.GetDoubles("V", 3);
    int[] outputFaces = output.GetInts("F", 4);
    Assert.Equal(faces, outputFaces);
    bool decreased = false;
    for (int f = 0; f < faces.Length / 4; f++) {
      int[] face = { faces[4 * f], faces[4 * f + 1], faces[4 * f + 2], faces[4 * f + 3] };
      double before = Math.Abs(MeshFixtures.QuadPlanarity(originalVertices, face));
      double after = Math.Abs(MeshFixtures.QuadPlanarity(planarizedVertices, face));
      Assert.True(after <= before + 1e-9, $"quad {f} planarity grew from {before} to {after}");
      if (before > 0.005) {
        Assert.True(after < before - 1e-5, $"quad {f} did not reduce its planarity");
        decreased = true;
      }
    }
    Assert.True(decreased);
    AssertResidualWarnings(output, threshold: 0.005);
  }

  [Fact]
  public void PlanarizationIsInvariantForASmallWarpedGrid() {
    const double scale = 1e-4;
    const double threshold = 0.005;
    Bundle largeInput = MeshFixtures.WarpedQuadGrid()
        .Add("max_iterations", 100).Add("threshold", threshold);
    Bundle largeOutput = GspCase.Call(
        "igmesh.planarize_quads", "warped_quad_grid", largeInput);

    Bundle unitSmallMesh = MeshFixtures.WarpedQuadGrid();
    double[] vertices = unitSmallMesh.GetDoubles("V", 3).Select(value => value * scale).ToArray();
    Bundle smallInput = MeshFixtures.Mesh(
        vertices, checked((int)unitSmallMesh.Rows("V")), unitSmallMesh.GetInts("F", 4),
        checked((int)unitSmallMesh.Rows("F")), 4)
        .Add("max_iterations", 100).Add("threshold", threshold);
    Bundle smallOutput = GspCase.Call(
        "igmesh.planarize_quads", "small_warped_quad_grid", smallInput);

    double[] largeVertices = largeOutput.GetDoubles("V", 3);
    double[] smallVertices = smallOutput.GetDoubles("V", 3);
    Assert.Equal(largeOutput.GetInts("F", 4), smallOutput.GetInts("F", 4));
    Assert.Equal(largeOutput.Warnings, smallOutput.Warnings);
    for (int value = 0; value < largeVertices.Length; value++) {
      Assert.InRange(Math.Abs(smallVertices[value] / scale - largeVertices[value]), 0, 1e-8);
    }
  }

  [Fact]
  public void PlanarizationKeepsMixedTrianglesAndVerticesUnusedByQuads() {
    const int side = 4;
    double[] vertices = new double[side * side * 3];
    for (int y = 0; y < side; y++) {
      for (int x = 0; x < side; x++) {
        int offset = 3 * (y * side + x);
        vertices[offset] = x;
        vertices[offset + 1] = y;
      }
    }
    vertices[3 * (side + 1) + 2] = 0.8;

    int[] faces = new int[(side - 1) * (side - 1) * 4 + 4];
    for (int y = 0; y < side - 1; y++) {
      for (int x = 0; x < side - 1; x++) {
        int a = y * side + x;
        int b = a + 1;
        int d = a + side;
        int c = d + 1;
        int offset = 4 * (y * (side - 1) + x);
        faces[offset] = a;
        faces[offset + 1] = b;
        faces[offset + 2] = c;
        faces[offset + 3] = d;
      }
    }

    Array.Resize(ref vertices, vertices.Length + 6);
    vertices[^6] = 20;
    vertices[^5] = 20;
    vertices[^4] = 1;
    vertices[^3] = 40;
    vertices[^2] = 40;
    vertices[^1] = 40;
    faces[^4] = 0;
    faces[^3] = 1;
    faces[^2] = side * side;
    faces[^1] = side * side;

    const double threshold = 0.005;
    Bundle input = MeshFixtures.Mesh(vertices, side * side + 2, faces, 10, 4)
        .Add("max_iterations", 100).Add("threshold", threshold);
    Bundle output = GspCase.Call(
        "igmesh.planarize_quads", "mixed_flat_warped_grid", input);
    double[] planarizedVertices = output.GetDoubles("V", 3);
    Assert.Equal(faces, output.GetInts("F", 4));
    Assert.Equal(MeshFixtures.Point(vertices, side * side),
        MeshFixtures.Point(planarizedVertices, side * side));
    Assert.Equal(MeshFixtures.Point(vertices, side * side + 1),
        MeshFixtures.Point(planarizedVertices, side * side + 1));
    bool hadFlatFace = false;
    for (int f = 0; f < faces.Length / 4 - 1; f++) {
      int[] face = { faces[4 * f], faces[4 * f + 1], faces[4 * f + 2], faces[4 * f + 3] };
      double before = Math.Abs(MeshFixtures.QuadPlanarity(vertices, face));
      double after = Math.Abs(MeshFixtures.QuadPlanarity(planarizedVertices, face));
      if (before == 0) {
        hadFlatFace = true;
        Assert.True(after <= threshold,
            $"flat quad {f} planarity grew above threshold to {after}");
      } else if (before > threshold) {
        Assert.True(after < before,
            $"warped quad {f} did not reduce its planarity from {before} to {after}; warnings: {string.Join(" | ", output.Warnings)}");
      }
    }
    Assert.True(hadFlatFace);
    AssertResidualWarnings(output, threshold);
  }

  [Fact]
  public void PlanarizationContinuesWhenConnectedQuadHasUndefinedPlanarity() {
    Bundle grid = MeshFixtures.WarpedQuadGrid();
    double[] vertices = grid.GetDoubles("V", 3);
    Array.Resize(ref vertices, vertices.Length + 9);
    for (int vertex = 9; vertex < 12; vertex++) {
      Array.Copy(vertices, 0, vertices, vertex * 3, 3);
    }

    int[] faces = grid.GetInts("F", 4);
    Array.Resize(ref faces, faces.Length + 4);
    faces[^4] = 0;
    faces[^3] = 9;
    faces[^2] = 10;
    faces[^1] = 11;

    Bundle input = MeshFixtures.Mesh(vertices, 12, faces, 5, 4)
        .Add("max_iterations", 100).Add("threshold", 0.005);
    // The last quad has four coincident points and undefined planarity.
    Bundle output = GspCase.Call(
        "igmesh.planarize_quads", "warped_grid_with_coincident_connected_quad", input,
        stable: false);

    double[] planarizedVertices = output.GetDoubles("V", 3);
    Assert.Equal(faces, output.GetInts("F", 4));
    Assert.All(planarizedVertices, value => Assert.True(double.IsFinite(value)));

    bool decreased = false;
    for (int faceIndex = 0; faceIndex < 4; faceIndex++) {
      int[] face = {
        faces[4 * faceIndex], faces[4 * faceIndex + 1],
        faces[4 * faceIndex + 2], faces[4 * faceIndex + 3]
      };
      double before = Math.Abs(MeshFixtures.QuadPlanarity(vertices, face));
      double after = Math.Abs(MeshFixtures.QuadPlanarity(planarizedVertices, face));
      if (after < before - 1e-5) {
        decreased = true;
      }
    }
    Assert.True(decreased, "the valid grid quads did not reduce their planarity");
    AssertResidualWarnings(output, threshold: 0.005);
  }

  [Fact]
  public void PlanarizationFitsAnIsolatedWarpedQuad() {
    Bundle input = MeshFixtures.Mesh(
        new double[] { 0, 0, 0, 1, 0, 0, 1, 1, 0.8, 0, 1, 0 }, 4,
        new[] { 0, 1, 2, 3 }, 1, 4).Add("max_iterations", 100).Add("threshold", 0.005);
    Bundle output = GspCase.Call("igmesh.planarize_quads", "one_warped_quad", input);
    double[] beforeVertices = input.GetDoubles("V", 3);
    double[] afterVertices = output.GetDoubles("V", 3);
    Assert.False(beforeVertices.SequenceEqual(afterVertices));
    Assert.Equal(input.GetInts("F", 4), output.GetInts("F", 4));
    double before = Math.Abs(MeshFixtures.QuadPlanarity(beforeVertices, input.GetInts("F", 4)));
    double after = Math.Abs(MeshFixtures.QuadPlanarity(afterVertices, input.GetInts("F", 4)));
    Assert.True(after < before,
        $"the isolated quad planarity did not decrease from {before} to {after}");
    AssertResidualWarnings(output, threshold: 0.005);
  }

  [Fact]
  public void PlanarizationReducesVerySmallNonzeroPlanarity() {
    Bundle input = MeshFixtures.WarpedQuadGrid();
    double[] vertices = input.GetDoubles("V", 3);
    vertices[3 * 4 + 2] = 1e-12;
    input = MeshFixtures.Mesh(vertices, 9, input.GetInts("F", 4), 4, 4)
        .Add("max_iterations", 100).Add("threshold", 1e-14);
    Bundle output = GspCase.Call("igmesh.planarize_quads", "tiny_warp", input);
    double[] planarized = output.GetDoubles("V", 3);
    int[] faces = input.GetInts("F", 4);
    for (int f = 0; f < faces.Length / 4; f++) {
      int[] face = { faces[4 * f], faces[4 * f + 1], faces[4 * f + 2], faces[4 * f + 3] };
      double before = Math.Abs(MeshFixtures.QuadPlanarity(vertices, face));
      double after = Math.Abs(MeshFixtures.QuadPlanarity(planarized, face));
      Assert.True(after < before, $"quad {f} did not reduce its planarity");
    }
    AssertResidualWarnings(output, threshold: 1e-14);
  }

  [Fact]
  public void PlanarizationKeepsAnAlreadyPlanarQuadMeshAtItsInputPositions() {
    Bundle grid = MeshFixtures.WarpedQuadGrid();
    double[] vertices = grid.GetDoubles("V", 3);
    for (int index = 2; index < vertices.Length; index += 3) {
      vertices[index] = 0.0;
    }
    Bundle input = MeshFixtures.Mesh(vertices, 9, grid.GetInts("F", 4), 4, 4)
        .Add("max_iterations", 100).Add("threshold", 0.005);
    Bundle output = GspCase.Call(
        "igmesh.planarize_quads", "planar_quad_grid", input);

    Assert.Equal(vertices, output.GetDoubles("V", 3));
    Assert.Equal(input.GetInts("F", 4), output.GetInts("F", 4));
    Assert.Empty(output.Warnings);
  }

  [Fact]
  public void PlanarizationKeepsEachDisconnectedQuadComponentCentroid() {
    Bundle grid = MeshFixtures.WarpedQuadGrid();
    double[] firstVertices = grid.GetDoubles("V", 3);
    double[] secondVertices = firstVertices.Select((value, index) =>
        value + (index % 3 == 0 ? 10 : index % 3 == 1 ? -4 : 3)).ToArray();
    double[] vertices = firstVertices.Concat(secondVertices).ToArray();
    int[] firstFaces = grid.GetInts("F", 4);
    int[] faces = firstFaces.Concat(firstFaces.Select(index => index + 9)).ToArray();
    Bundle input = MeshFixtures.Mesh(vertices, 18, faces, 8, 4)
        .Add("max_iterations", 100).Add("threshold", 0.005);
    Bundle output = GspCase.Call(
        "igmesh.planarize_quads", "two_disconnected_warped_grids", input);

    double[] planarized = output.GetDoubles("V", 3);
    Assert.Equal(faces, output.GetInts("F", 4));
    AssertComponentCentroid(input.GetDoubles("V", 3), planarized,
        Enumerable.Range(0, 9));
    AssertComponentCentroid(input.GetDoubles("V", 3), planarized,
        Enumerable.Range(9, 9));
    AssertResidualWarnings(output, threshold: 0.005);
  }

  [Fact]
  public void ZeroPlanarizationIterationsReturnTheInputVertices() {
    Bundle input = MeshFixtures.WarpedQuadGrid().Add("max_iterations", 0).Add("threshold", 0.005);
    Bundle output = GspCase.Call("igmesh.planarize_quads", "zero_iterations", input);
    Assert.Equal(input.GetDoubles("V", 3), output.GetDoubles("V", 3));
    Assert.Equal(input.GetInts("F", 4), output.GetInts("F", 4));
    AssertResidualWarnings(output, threshold: 0.005);
  }

  [Fact]
  public void PlanarizationRejectsInt32MaximumIterations() {
    Bundle input = MeshFixtures.WarpedQuadGrid()
        .Add("max_iterations", int.MaxValue).Add("threshold", 0.005);
    GspException error = GspCase.CallExpectError(
        "igmesh.planarize_quads", "iterations_int_max", input, "max_iterations");
    Assert.Equal(GspStatus.BadInput, error.Status);
  }

  [Fact]
  public void PlanarizationRejectsNonpositiveThreshold() {
    Bundle input = MeshFixtures.WarpedQuadGrid().Add("max_iterations", 100).Add("threshold", 0.0);
    GspException error = GspCase.CallExpectError(
        "igmesh.planarize_quads", "zero_threshold", input, "threshold");
    Assert.Equal(GspStatus.BadInput, error.Status);
  }

  [Fact]
  public void PlanarizationReturnsAnEmptyMeshWithoutQuads() {
    Bundle input = MeshFixtures.Mesh(Array.Empty<double>(), 0, Array.Empty<int>(), 0, 4)
        .Add("max_iterations", 100).Add("threshold", 0.005);
    Bundle output = GspCase.Call("igmesh.planarize_quads", "empty_mesh", input);
    Assert.Empty(output.GetDoubles("V", 3));
    Assert.Empty(output.GetInts("F", 4));
    Assert.Empty(output.Warnings);
  }

  [Fact]
  public void PlanarizationKeepsAnUnreferencedVertexInPlace() {
    Bundle input = MeshFixtures.WarpedQuadGrid();
    double[] vertices = input.GetDoubles("V", 3);
    Array.Resize(ref vertices, vertices.Length + 3);
    vertices[^3] = 9;
    input = MeshFixtures.Mesh(vertices, 10, input.GetInts("F", 4), 4, 4)
        .Add("max_iterations", 100).Add("threshold", 0.005);
    Bundle output = GspCase.Call("igmesh.planarize_quads", "unreferenced_vertex", input);
    Assert.Equal(9, output.GetDoubles("V", 3)[^3]);
    Assert.Equal(input.GetInts("F", 4), output.GetInts("F", 4));
    AssertResidualWarnings(output, threshold: 0.005);
  }

  [Fact]
  public void PlanarizationKeepsARhinoTriangleStoredAsAQuad() {
    Bundle input = MeshFixtures.Mesh(
        new double[] { 0, 0, 0, 1, 0, 0, 0, 1, 0 }, 3,
        new[] { 0, 1, 2, 2 }, 1, 4).Add("max_iterations", 100).Add("threshold", 0.005);
    Bundle output = GspCase.Call("igmesh.planarize_quads", "repeated_vertex", input);
    Assert.Equal(input.GetDoubles("V", 3), output.GetDoubles("V", 3));
    Assert.Equal(input.GetInts("F", 4), output.GetInts("F", 4));
    Assert.Empty(output.Warnings);
  }

  private static void AssertResidualWarnings(Bundle output, double threshold) {
    double[] vertices = output.GetDoubles("V", 3);
    int[] faces = output.GetInts("F", 4);
    int aboveThreshold = 0;
    int undefinedPlanarity = 0;
    for (int face = 0; face < faces.Length / 4; face++) {
      int[] quad = { faces[4 * face], faces[4 * face + 1], faces[4 * face + 2], faces[4 * face + 3] };
      if (quad.Distinct().Count() != 4) {
        continue;
      }
      double planarity = MeshFixtures.QuadPlanarity(vertices, quad);
      if (!double.IsFinite(planarity)) {
        undefinedPlanarity++;
      } else if (Math.Abs(planarity) > threshold) {
        aboveThreshold++;
      }
    }
    var expected = new List<string>();
    if (aboveThreshold > 0) {
      string noun = aboveThreshold == 1 ? "quad remains" : "quads remain";
      expected.Add($"planarize_quads: {aboveThreshold} true {noun} above the threshold after the last iteration.");
    }
    if (undefinedPlanarity > 0) {
      string noun = undefinedPlanarity == 1 ? "quad has" : "quads have";
      expected.Add($"planarize_quads: {undefinedPlanarity} true {noun} undefined planarity after the last iteration.");
    }
    Assert.Equal(expected, output.Warnings);
  }

  private static void AssertComponentCentroid(
      double[] input, double[] output, IEnumerable<int> vertices) {
    int[] indices = vertices.ToArray();
    for (int axis = 0; axis < 3; axis++) {
      double inputCentroid = indices.Average(index => input[3 * index + axis]);
      double outputCentroid = indices.Average(index => output[3 * index + axis]);
      Assert.InRange(Math.Abs(inputCentroid - outputCentroid), 0, 1e-9);
    }
  }
}
