#nullable enable

using System;
using System.Linq;
using Gsp;
using Xunit;

namespace IgMesh.Tests;

public class GeodesicTests {
  [Theory]
  [InlineData(0, 1, false, "grid_source_0")]
  [InlineData(14, 1, false, "grid_source_14")]
  [InlineData(0, 2, false, "scaled_grid_source_0")]
  [InlineData(0, 1, true, "alternate_faces_source_0")]
  public void HeatDistancesApproximateEuclideanDistanceOnAFlatGrid(
      int source, double scale, bool alternate, string caseName) {
    Bundle input = MeshFixtures.TriangleGrid(cells: 5, scale: scale, alternate: alternate)
        .Add("sources", new[] { source });
    Bundle output = GspCase.Call("igmesh.heat_geodesic", caseName, input);
    double[] distances = output.GetDoubles("D", 1);
    double[] vertices = input.GetDoubles("V", 3);
    Assert.Empty(output.Warnings);
    Assert.Equal(input.Rows("V"), output.Rows("D"));
    const double maxGridDistanceError = 0.8;
    for (int vertex = 0; vertex < distances.Length; vertex++) {
      double dx = vertices[3 * vertex] - vertices[3 * source];
      double dy = vertices[3 * vertex + 1] - vertices[3 * source + 1];
      double exact = Math.Sqrt(dx * dx + dy * dy);
      Assert.InRange(Math.Abs(distances[vertex] - exact), 0, maxGridDistanceError);
    }
  }

  [Fact]
  public void MultipleSourcesAreNonnegativeAndDuplicatesDoNotChangeDistances() {
    Bundle mesh = MeshFixtures.TriangleGrid(cells: 5);
    Bundle distinctInput = mesh.Add("sources", new[] { 0, 14 });
    Bundle duplicateInput = MeshFixtures.TriangleGrid(cells: 5)
        .Add("sources", new[] { 0, 14, 14 });
    Bundle distinct = GspCase.Call(
        "igmesh.heat_geodesic", "multi_source_0_14", distinctInput);
    Bundle duplicate = GspCase.Call(
        "igmesh.heat_geodesic", "multi_source_duplicate_0_14", duplicateInput);
    double[] distinctDistances = distinct.GetDoubles("D", 1);
    double[] duplicateDistances = duplicate.GetDoubles("D", 1);

    Assert.Equal(distinctDistances, duplicateDistances);
    Assert.All(distinctDistances, value => Assert.True(value >= 0.0));
    Assert.Contains(distinctDistances, value => value > 0.0);
    Assert.Equal(0.0, distinctDistances[0]);
    Assert.Equal(0.0, distinctDistances[14]);
    Assert.Equal(0.0, duplicateDistances[0]);
    Assert.Equal(0.0, duplicateDistances[14]);
    Assert.Empty(distinct.Warnings);
    Assert.Equal(new[] {
      "heat_geodesic: 1 duplicate source index was ignored."
    }, duplicate.Warnings);
  }

  [Fact]
  public void HeatGeodesicReturnsInfinityForAnEmptySourceList() {
    Bundle input = MeshFixtures.TriangleGrid(cells: 2).Add("sources", Array.Empty<int>());
    Bundle output = GspCase.Call("igmesh.heat_geodesic", "empty_sources", input);
    double[] distances = output.GetDoubles("D", 1);

    Assert.All(distances, value => Assert.Equal(double.PositiveInfinity, value));
    Assert.Equal(new[] {
      "heat_geodesic: 9 vertex distances are +infinity because their components have no source."
    }, output.Warnings);
  }

  [Fact]
  public void HeatGeodesicReturnsInfinityForAComponentWithoutASource() {
    Bundle grid = MeshFixtures.TriangleGrid(cells: 2);
    int gridVertexCount = (int)grid.Rows("V");
    double[] vertices = grid.GetDoubles("V", 3).Concat(new double[] {
      4, 0, 0, 5, 0, 0, 4, 1, 0
    }).ToArray();
    int[] faces = grid.GetInts("F", 3).Concat(new[] {
      gridVertexCount, gridVertexCount + 1, gridVertexCount + 2
    }).ToArray();
    Bundle input = MeshFixtures.Mesh(vertices, gridVertexCount + 3,
        faces, faces.Length / 3, 3).Add("sources", new[] { 0 });
    Bundle output = GspCase.Call("igmesh.heat_geodesic", "two_components", input);
    double[] distances = output.GetDoubles("D", 1);
    Assert.All(distances.Take(gridVertexCount), value => Assert.True(double.IsFinite(value)));
    Assert.All(distances.Skip(gridVertexCount),
        value => Assert.Equal(double.PositiveInfinity, value));
    Assert.Equal(new[] {
      "heat_geodesic: 3 vertex distances are +infinity because their components have no source."
    }, output.Warnings);
  }

  [Fact]
  public void HeatGeodesicKeepsSolvableComponentsWhenAnotherSourceComponentHasNoInteriorVertex() {
    Bundle input = GridAndBoundaryTriangle(new[] { 0, 9 });
    Bundle output = GspCase.Call(
        "igmesh.heat_geodesic", "partial_no_interior_component", input);
    double[] distances = output.GetDoubles("D", 1);
    int gridVertexCount = (int)MeshFixtures.TriangleGrid(cells: 2).Rows("V");
    Assert.All(distances.Take(gridVertexCount), value => Assert.True(double.IsFinite(value)));
    Assert.All(distances.Skip(gridVertexCount), value => Assert.True(double.IsNaN(value)));
    Assert.Equal(new[] {
      "heat_geodesic: 3 vertex distances are NaN because their source components have no interior vertex."
    }, output.Warnings);
  }

  [Fact]
  public void HeatGeodesicKeepsUnreachableValuesWhenTheSourcedComponentHasNoInteriorVertex() {
    Bundle input = GridAndBoundaryTriangle(new[] { 9 });
    Bundle output = GspCase.Call(
        "igmesh.heat_geodesic", "no_interior_source_with_unreachable", input);
    double[] distances = output.GetDoubles("D", 1);

    Assert.Equal(9, distances.Count(double.IsPositiveInfinity));
    Assert.Equal(3, distances.Count(double.IsNaN));
    Assert.All(distances.Take(9),
        value => Assert.Equal(double.PositiveInfinity, value));
    Assert.All(distances.Skip(9), value => Assert.True(double.IsNaN(value)));
    Assert.Equal(new[] {
      "heat_geodesic: 3 vertex distances are NaN because their source components have no interior vertex.",
      "heat_geodesic: 9 vertex distances are +infinity because their components have no source."
    }, output.Warnings);
  }

  [Fact]
  public void HeatGeodesicMarksVerticesWithoutUsableFacesAsNaN() {
    Bundle input = GridWithSkippedFace(source: 0);
    // This case intentionally includes one exact zero-area face.
    Bundle output = GspCase.Call(
        "igmesh.heat_geodesic", "skipped_face_source_0", input, stable: false);
    double[] distances = output.GetDoubles("D", 1);
    int gridVertexCount = (int)MeshFixtures.TriangleGrid(cells: 2).Rows("V");
    Assert.All(distances.Take(gridVertexCount), value => Assert.True(double.IsFinite(value)));
    Assert.All(distances.Skip(gridVertexCount), value => Assert.True(double.IsNaN(value)));
    Assert.Equal(new[] {
      "heat_geodesic: 1 zero-area face was skipped.",
      "heat_geodesic: 4 vertices have no incident positive-area face; their distances are NaN."
    }, output.Warnings);

    // This case uses the same exact zero-area face with a different source.
    Bundle second = GspCase.Call(
        "igmesh.heat_geodesic", "skipped_face_source_4",
        GridWithSkippedFace(source: 4), stable: false);
    Assert.Equal(output.Warnings, second.Warnings);
  }

  [Fact]
  public void HeatGeodesicKeepsFacesWithFiniteCoordinatesWhoseDifferencesOverflow() {
    Bundle input = GridWithOverflowingEdgeDifferenceFace(source: 0);
    Bundle output = GspCase.Call(
        "igmesh.heat_geodesic", "edge_difference_overflow_source_free", input);
    double[] distances = output.GetDoubles("D", 1);
    int gridVertexCount = (int)MeshFixtures.TriangleGrid(cells: 2).Rows("V");
    Assert.All(distances.Take(gridVertexCount), value => Assert.True(double.IsFinite(value)));
    Assert.All(distances.Skip(gridVertexCount),
        value => Assert.Equal(double.PositiveInfinity, value));
    Assert.Equal(new[] {
      "heat_geodesic: 3 vertex distances are +infinity because their components have no source."
    }, output.Warnings);
  }

  [Fact]
  public void HeatGeodesicReturnsNaNWhenAReachableDistanceOverflows() {
    Bundle grid = MeshFixtures.TriangleGrid(cells: 2);
    double[] vertices = grid.GetDoubles("V", 3);
    for (int i = 0; i < vertices.Length; i++) {
      vertices[i] *= 8.5e307;
    }
    Bundle input = MeshFixtures.Mesh(vertices, (int)grid.Rows("V"),
        grid.GetInts("F", 3), (int)grid.Rows("F"), 3).Add("sources", new[] { 0 });
    // stable: false: the coordinates are near the largest double on purpose. On Windows,
    // a 1-ulp change of them makes the precomputation fail (CI and the ETH machine,
    // 2026-12-19), so the result of this case depends on rounding by design.
    Bundle output = GspCase.Call("igmesh.heat_geodesic", "reachable_overflow", input,
                                 stable: false);
    double[] distances = output.GetDoubles("D", 1);
    Assert.Equal(0, distances[0]);
    Assert.Equal(3, distances.Count(double.IsNaN));
    Assert.Equal(new[] {
      "heat_geodesic: 3 reachable vertex distances are NaN because the heat method returned nonfinite values."
    }, output.Warnings);
  }

  [Fact]
  public void HeatGeodesicReturnsFiniteDistancesAtExtremeCoordinates() {
    Bundle grid = MeshFixtures.TriangleGrid(cells: 2);
    double[] vertices = grid.GetDoubles("V", 3);
    for (int i = 0; i < vertices.Length; i += 3) {
      vertices[i] = (vertices[i] - 1.0) * 1e308;
      vertices[i + 1] = (vertices[i + 1] - 1.0) * 1e308;
      vertices[i + 2] = 0.0;
    }
    Bundle input = MeshFixtures.Mesh(vertices, (int)grid.Rows("V"),
        grid.GetInts("F", 3), (int)grid.Rows("F"), 3).Add("sources", new[] { 4 });
    Bundle output = GspCase.Call(
        "igmesh.heat_geodesic", "extreme_coordinates", input);
    double[] distances = output.GetDoubles("D", 1);

    Assert.Equal(input.Rows("V"), output.Rows("D"));
    Assert.All(distances, value => Assert.True(double.IsFinite(value) && value >= 0.0));
    Assert.Equal(0.0, distances[4]);
  }

  [Fact]
  public void HeatGeodesicRejectsAMeshWithOnlyBoundaryVertices() {
    Bundle input = MeshFixtures.Mesh(
        new double[] { 0, 0, 0, 1, 0, 0, 0, 1, 0 }, 3,
        new[] { 0, 1, 2 }, 1, 3).Add("sources", new[] { 0 });
    GspException error = GspCase.CallExpectError(
        "igmesh.heat_geodesic", "one_triangle", input,
        "no defined distances for a sourced component");
    Assert.Equal(GspStatus.FunctionError, error.Status);
  }

  [Fact]
  public void HeatGeodesicAcceptsANonManifoldEdgeWithInteriorVertices() {
    Bundle grid = MeshFixtures.TriangleGrid(cells: 4);
    const int gridVertexCount = 25;
    const int source = 18;
    double[] vertices = grid.GetDoubles("V", 3).Concat(new double[] { 1.5, 1.5, 1 }).ToArray();
    int[] faces = grid.GetInts("F", 3).Concat(new[] { 6, 12, gridVertexCount }).ToArray();
    Bundle input = MeshFixtures.Mesh(vertices, gridVertexCount + 1,
        faces, faces.Length / 3, 3).Add("sources", new[] { source });
    Bundle output = GspCase.Call("igmesh.heat_geodesic", "nonmanifold_edge", input);
    double[] distances = output.GetDoubles("D", 1);
    for (int vertex = 0; vertex < gridVertexCount; vertex++) {
      double dx = vertex % 5 - source % 5;
      double dy = vertex / 5 - source / 5;
      double exact = Math.Sqrt(dx * dx + dy * dy);
      Assert.InRange(Math.Abs(distances[vertex] - exact), 0, 0.8);
    }
    Assert.Equal(0.0, distances[source]);
    Assert.True(double.IsFinite(distances[^1]));
    Assert.Empty(output.Warnings);
  }

  [Fact]
  public void HeatGeodesicAcceptsANonManifoldVertexWithInteriorVertices() {
    const int side = 5;
    const int patchVertexCount = side * side;
    const int source = 12;
    Bundle input = NonManifoldVertexMesh().Add("sources", new[] { source });
    Bundle output = GspCase.Call("igmesh.heat_geodesic", "nonmanifold_vertex", input);
    double[] distances = output.GetDoubles("D", 1);
    for (int vertex = 0; vertex < patchVertexCount; vertex++) {
      double dx = vertex % side - source % side;
      double dy = vertex / side - source / side;
      double exact = Math.Sqrt(dx * dx + dy * dy);
      Assert.InRange(Math.Abs(distances[vertex] - exact), 0, 0.8);
    }
    double sourceToSharedVertex = Math.Sqrt(8.0);
    for (int vertex = patchVertexCount; vertex < distances.Length; vertex++) {
      int original = vertex - (patchVertexCount - 1);
      double x = original % side;
      double y = original / side;
      double exact = sourceToSharedVertex + Math.Sqrt(x * x + y * y);
      Assert.InRange(Math.Abs(distances[vertex] - exact), 0, 0.8);
    }
    Assert.Equal(0.0, distances[source]);
    Assert.Empty(output.Warnings);
  }

  [Fact]
  public void HeatGeodesicRejectsAMeshWithNoUsableFaces() {
    Bundle input = MeshFixtures.Mesh(
        new double[] { 0, 0, 0, 1, 0, 0, 2, 0, 0 }, 3,
        new[] { 0, 1, 2 }, 1, 3).Add("sources", new[] { 0 });
    GspException error = GspCase.CallExpectError(
        "igmesh.heat_geodesic", "zero_area_face", input,
        "mesh has no positive-area faces for heat geodesics");
    Assert.Equal(GspStatus.FunctionError, error.Status);
  }

  [Fact]
  public void HeatGeodesicRejectsAnEmptyFaceArray() {
    Bundle input = MeshFixtures.Mesh(new double[] { 0, 0, 0 }, 1, Array.Empty<int>(), 0, 3)
        .Add("sources", new[] { 0 });
    GspException error = GspCase.CallExpectError(
        "igmesh.heat_geodesic", "empty_faces", input,
        "mesh has no positive-area faces for heat geodesics");
    Assert.Equal(GspStatus.FunctionError, error.Status);
  }

  [Fact]
  public void HeatGeodesicRejectsAnOutOfRangeSourceIndexBeforeNativeCode() {
    Bundle input = MeshFixtures.TriangleGrid().Add("sources", new[] { int.MaxValue });
    GspException error = GspCase.CallExpectError(
        "igmesh.heat_geodesic", "source_index_max", input,
        "has the index 2147483647");
    Assert.Equal(GspStatus.BadInput, error.Status);
  }

  private static Bundle GridWithSkippedFace(int source) {
    Bundle grid = MeshFixtures.TriangleGrid(cells: 2);
    int gridVertexCount = (int)grid.Rows("V");
    double[] vertices = grid.GetDoubles("V", 3).Concat(new double[] {
      3, 3, 0, 4, 3, 0, 5, 3, 0, 6, 3, 0
    }).ToArray();
    int[] faces = grid.GetInts("F", 3).Concat(new[] {
      gridVertexCount, gridVertexCount + 1, gridVertexCount + 2
    }).ToArray();
    return MeshFixtures.Mesh(vertices, gridVertexCount + 4,
        faces, faces.Length / 3, 3).Add("sources", new[] { source });
  }

  private static Bundle GridAndBoundaryTriangle(int[] sources) {
    Bundle grid = MeshFixtures.TriangleGrid(cells: 2);
    int gridVertexCount = (int)grid.Rows("V");
    double[] vertices = grid.GetDoubles("V", 3).Concat(new double[] {
      4, 0, 0, 5, 0, 0, 4, 1, 0
    }).ToArray();
    int[] faces = grid.GetInts("F", 3).Concat(new[] {
      gridVertexCount, gridVertexCount + 1, gridVertexCount + 2
    }).ToArray();
    return MeshFixtures.Mesh(vertices, gridVertexCount + 3,
        faces, faces.Length / 3, 3).Add("sources", sources);
  }

  private static Bundle GridWithOverflowingEdgeDifferenceFace(int source) {
    Bundle grid = MeshFixtures.TriangleGrid(cells: 2);
    int gridVertexCount = (int)grid.Rows("V");
    double[] vertices = grid.GetDoubles("V", 3).Concat(new double[] {
      -1e308, 0, 0, 1e308, 0, 0, 0, 1, 0
    }).ToArray();
    int[] faces = grid.GetInts("F", 3).Concat(new[] {
      gridVertexCount, gridVertexCount + 1, gridVertexCount + 2
    }).ToArray();
    return MeshFixtures.Mesh(vertices, gridVertexCount + 3,
        faces, faces.Length / 3, 3).Add("sources", new[] { source });
  }

  private static Bundle NonManifoldVertexMesh() {
    Bundle patch = MeshFixtures.TriangleGrid(cells: 4);
    int patchVertexCount = (int)patch.Rows("V");
    double[] firstVertices = patch.GetDoubles("V", 3);
    double[] secondVertices = patch.GetDoubles("V", 3);
    for (int i = 0; i < patchVertexCount; i++) {
      double x = secondVertices[3 * i];
      double y = secondVertices[3 * i + 1];
      secondVertices[3 * i] = 0;
      secondVertices[3 * i + 1] = x;
      secondVertices[3 * i + 2] = y;
    }
    double[] vertices = firstVertices.Concat(
        secondVertices.Skip(3).ToArray()).ToArray();
    int[] firstFaces = patch.GetInts("F", 3);
    int[] secondFaces = patch.GetInts("F", 3)
        .Select(index => index == 0 ? 0 : patchVertexCount + index - 1).ToArray();
    int[] faces = firstFaces.Concat(secondFaces).ToArray();
    return MeshFixtures.Mesh(vertices, 2 * patchVertexCount - 1,
        faces, faces.Length / 3, 3);
  }
}
