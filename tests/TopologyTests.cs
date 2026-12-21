#nullable enable

using System;
using System.Linq;
using Gsp;
using Xunit;

namespace IgMesh.Tests;

public class TopologyTests {
  [Fact]
  public void OctahedronAdjacencyIsSortedAndHasFourNeighborsPerVertex() {
    Bundle output = GspCase.Call(
        "igmesh.vertex_adjacency", "octahedron", MeshFixtures.Octahedron());
    int[][] expected = {
      new[] { 2, 3, 4, 5 }, new[] { 2, 3, 4, 5 },
      new[] { 0, 1, 4, 5 }, new[] { 0, 1, 4, 5 },
      new[] { 0, 1, 2, 3 }, new[] { 0, 1, 2, 3 }
    };
    int[][] actual = output.GetRaggedInts("adjacency");
    Assert.Equal(expected.Length, actual.Length);
    for (int i = 0; i < expected.Length; i++) {
      Assert.Equal(expected[i], actual[i]);
    }
  }

  [Fact]
  public void TriangleStoredAsAQuadHasNoSelfEdgeAndKeepsAnUnreferencedVertex() {
    Bundle input = MeshFixtures.Mesh(
        new double[] { 0, 0, 0, 1, 0, 0, 0, 1, 0, 2, 2, 0 }, 4,
        new[] { 0, 1, 2, 2 }, 1, 4);
    Bundle output = GspCase.Call("igmesh.vertex_adjacency", "triangle_quad_unreferenced", input);
    int[][] actual = output.GetRaggedInts("adjacency");
    Assert.Equal(4, actual.Length);
    Assert.Equal(new[] { 1, 2 }, actual[0]);
    Assert.Equal(new[] { 0, 2 }, actual[1]);
    Assert.Equal(new[] { 0, 1 }, actual[2]);
    Assert.Empty(actual[3]);
  }

  [Fact]
  public void EmptyFacesReturnOneEmptyListForEachVertex() {
    Bundle input = MeshFixtures.Mesh(new double[] { 0, 0, 0, 1, 0, 0 }, 2,
                                    Array.Empty<int>(), 0, 3);
    Bundle output = GspCase.Call("igmesh.vertex_adjacency", "empty_faces", input);
    int[][] actual = output.GetRaggedInts("adjacency");
    Assert.Equal(2, actual.Length);
    Assert.All(actual, Assert.Empty);
  }

  [Fact]
  public void NonManifoldFacesStillReturnTheirEdgeAdjacency() {
    Bundle input = MeshFixtures.Mesh(
        new double[] { 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, -1, 0, 0, 0, 1 }, 5,
        new[] { 0, 1, 2, 1, 0, 3, 0, 1, 4 }, 3, 3);
    Bundle output = GspCase.Call("igmesh.vertex_adjacency", "nonmanifold_edge", input);
    int[][] actual = output.GetRaggedInts("adjacency");
    Assert.Equal(new[] { 1, 2, 3, 4 }, actual[0]);
    Assert.Equal(new[] { 0, 2, 3, 4 }, actual[1]);
  }

  [Fact]
  public void NonfiniteVertexCoordinatesDoNotAffectAdjacency() {
    Bundle input = MeshFixtures.Mesh(
        new[] { double.NaN, 0, 0, double.PositiveInfinity, 1, 0,
                double.NegativeInfinity, 0, 1 }, 3,
        new[] { 0, 1, 2 }, 1, 3);
    Bundle output = GspCase.Call(
        "igmesh.vertex_adjacency", "nonfinite_vertex_coordinates", input);
    int[][] actual = output.GetRaggedInts("adjacency");
    Assert.Equal(new[] { 1, 2 }, actual[0]);
    Assert.Equal(new[] { 0, 2 }, actual[1]);
    Assert.Equal(new[] { 0, 1 }, actual[2]);
    Assert.Empty(output.Warnings);
  }

  [Fact]
  public void VertexTriangleAdjacencyPairsEachFaceWithItsLocalCorner() {
    Bundle input = MeshFixtures.TwoTriangleSquare(includeUnusedVertex: true);
    Bundle output = GspCase.Call(
        "igmesh.vertex_triangle_adjacency", "two_triangles", input);
    int[][] faces = output.GetRaggedInts("face");
    int[][] corners = output.GetRaggedInts("corner");
    int[][] expectedFaces = {
      new[] { 0, 1 }, new[] { 0 }, new[] { 0, 1 }, new[] { 1 }, Array.Empty<int>()
    };
    int[][] expectedCorners = {
      new[] { 0, 0 }, new[] { 1 }, new[] { 2, 1 }, new[] { 2 }, Array.Empty<int>()
    };

    Assert.Equal(expectedFaces.Length, faces.Length);
    Assert.Equal(expectedCorners.Length, corners.Length);
    for (int vertex = 0; vertex < faces.Length; vertex++) {
      Assert.Equal(expectedFaces[vertex], faces[vertex]);
      Assert.Equal(expectedCorners[vertex], corners[vertex]);
      Assert.Equal(faces[vertex].Length, corners[vertex].Length);
    }
    Assert.Empty(output.Warnings);
  }

  [Fact]
  public void VertexTriangleAdjacencyReturnsEmptyListsForVerticesWithoutFaces() {
    Bundle input = MeshFixtures.Mesh(
        new double[] { 0, 0, 0, 1, 0, 0, 0, 1, 0 }, 3,
        Array.Empty<int>(), 0, 3);
    Bundle output = GspCase.Call(
        "igmesh.vertex_triangle_adjacency", "empty_faces", input);

    Assert.Equal(3, output.GetRaggedInts("face").Length);
    Assert.All(output.GetRaggedInts("face"), Assert.Empty);
    Assert.All(output.GetRaggedInts("corner"), Assert.Empty);
    Assert.Empty(output.Warnings);
  }

  [Fact]
  public void TriangleAdjacencyMatchesTheSharedEdgeAndBoundaryEdges() {
    Bundle output = GspCase.Call(
        "igmesh.triangle_adjacency", "two_triangles",
        MeshFixtures.TwoTriangleSquare());
    int[] faces = output.GetInts("TT", 3);
    int[] corners = output.GetInts("TTI", 3);

    Assert.Equal(new[] { -1, -1, 1, 0, -1, -1 }, faces);
    Assert.Equal(new[] { -1, -1, 0, 2, -1, -1 }, corners);
    Assert.Empty(output.Warnings);
  }

  [Fact]
  public void TriangleAdjacencyMarksNonmanifoldEdgesAsNoNeighbor() {
    Bundle output = GspCase.Call(
        "igmesh.triangle_adjacency", "three_faces_on_edge",
        MeshFixtures.ThreeTrianglesOnOneEdge());
    int[] faces = output.GetInts("TT", 3);
    int[] corners = output.GetInts("TTI", 3);

    Assert.Equal(9, faces.Length);
    Assert.Equal(9, corners.Length);
    Assert.All(faces, value => Assert.Equal(-1, value));
    Assert.All(corners, value => Assert.Equal(-1, value));
    Assert.Equal(new[] {
      "triangle_adjacency: 1 edge has more than two incident triangle sides; TT and TTI use -1 across it."
    }, output.Warnings);
  }

  [Fact]
  public void TriangleAdjacencyReturnsTheSharedEdgeEvenWhenOrientationIsInconsistent() {
    Bundle input = MeshFixtures.Mesh(
        new double[] { 0, 0, 0, 1, 0, 0, 0, 1, 0, 1, 1, 0 }, 4,
        new[] { 0, 1, 2, 0, 3, 2 }, 2, 3);
    Bundle output = GspCase.Call(
        "igmesh.triangle_adjacency", "inconsistent_orientation", input);

    Assert.Equal(new[] { -1, -1, 1, -1, -1, 0 }, output.GetInts("TT", 3));
    Assert.Equal(new[] { -1, -1, 2, -1, -1, 2 }, output.GetInts("TTI", 3));
    Assert.Equal(new[] {
      "triangle_adjacency: 1 shared edge has inconsistent orientation; both incident triangles direct it the same way."
    }, output.Warnings);
  }

  [Fact]
  public void TriangleAdjacencyKeepsTheRepeatedEdgeWarning() {
    Bundle input = MeshFixtures.Mesh(
        new double[] { 0, 0, 0, 1, 0, 0 }, 2,
        new[] { 0, 1, 0 }, 1, 3);
    Bundle output = GspCase.Call(
        "igmesh.triangle_adjacency", "repeated_edge_in_triangle", input);

    Assert.All(output.GetInts("TT", 3), value => Assert.Equal(-1, value));
    Assert.All(output.GetInts("TTI", 3), value => Assert.Equal(-1, value));
    Assert.Equal(new[] {
      "triangle_adjacency: 1 edge is repeated within a triangle; TT and TTI use -1 across it."
    }, output.Warnings);
  }

  [Fact]
  public void TriangleAdjacencyReturnsEmptyArraysForEmptyFaces() {
    Bundle input = MeshFixtures.Mesh(
        new double[] { 0, 0, 0 }, 1, Array.Empty<int>(), 0, 3);
    Bundle output = GspCase.Call("igmesh.triangle_adjacency", "empty_faces", input);

    Assert.Empty(output.GetInts("TT", 3));
    Assert.Empty(output.GetInts("TTI", 3));
    Assert.Empty(output.Warnings);
  }

  [Fact]
  public void BoundaryLoopsReturnTheFaceOrientedSquareBoundary() {
    Bundle output = GspCase.Call(
        "igmesh.boundary_loops", "square_boundary",
        MeshFixtures.TwoTriangleSquare());
    int[][] loops = output.GetRaggedInts("loops");

    Assert.Single(loops);
    Assert.Equal(new[] { 0, 1, 2, 3 }, loops[0]);
    Assert.Empty(output.Warnings);
  }

  [Fact]
  public void BoundaryLoopsOmitAPinchedComponentAndWarnWithItsVertexCount() {
    Bundle output = GspCase.Call(
        "igmesh.boundary_loops", "pinched_boundary",
        MeshFixtures.PinchedBoundary());

    Assert.Empty(output.GetRaggedInts("loops"));
    Assert.Equal(new[] {
      "boundary_loops: 5 boundary vertices belong to components that do not form simple cycles; those components were omitted."
    }, output.Warnings);
  }

  [Fact]
  public void BoundaryLoopsUseSingularWarningForOneMalformedVertex() {
    Bundle input = MeshFixtures.Mesh(
        new double[] { 0, 0, 0, 1, 0, 0 }, 2,
        new[] { 0, 0, 1 }, 1, 3);
    // This repeated-vertex triangle creates an exact degenerate boundary component.
    Bundle output = GspCase.Call(
        "igmesh.boundary_loops", "one_degenerate_vertex", input, stable: false);

    Assert.Empty(output.GetRaggedInts("loops"));
    Assert.Equal(new[] {
      "boundary_loops: 1 boundary vertex belongs to a component that does not form a simple cycle; that component was omitted."
    }, output.Warnings);
  }

  [Fact]
  public void BoundaryLoopsReturnNoCyclesForEmptyFaces() {
    Bundle input = MeshFixtures.Mesh(
        new double[] { 0, 0, 0 }, 1, Array.Empty<int>(), 0, 3);
    Bundle output = GspCase.Call("igmesh.boundary_loops", "empty_faces", input);

    Assert.Empty(output.GetRaggedInts("loops"));
    Assert.Empty(output.Warnings);
  }

  [Fact]
  public void BoundaryEdgesReturnIncidentFacesAndOppositeCornerIndices() {
    Bundle output = GspCase.Call(
        "igmesh.boundary_edges", "square_boundary",
        MeshFixtures.TwoTriangleSquare());
    int[] edges = output.GetInts("edges", 2);
    int[] faces = output.GetInts("face", 1);
    int[] localEdges = output.GetInts("local_edge", 1);
    (int A, int B, int Face, int LocalEdge)[] actual =
        Enumerable.Range(0, faces.Length)
            .Select(index => (edges[2 * index], edges[2 * index + 1],
                              faces[index], localEdges[index]))
            .ToArray();
    (int A, int B, int Face, int LocalEdge)[] expected = {
      (0, 1, 0, 2), (3, 0, 1, 1), (1, 2, 0, 0), (2, 3, 1, 0)
    };

    Assert.Equal(4, edges.Length / 2);
    Assert.Equal(4, faces.Length);
    Assert.Equal(4, localEdges.Length);
    foreach (var boundaryEdge in expected) {
      Assert.Contains(boundaryEdge, actual);
    }
    Assert.Empty(output.Warnings);
  }

  [Fact]
  public void BoundaryEdgesReturnEmptyArraysForEmptyFaces() {
    Bundle input = MeshFixtures.Mesh(
        new double[] { 0, 0, 0 }, 1, Array.Empty<int>(), 0, 3);
    Bundle output = GspCase.Call("igmesh.boundary_edges", "empty_faces", input);

    Assert.Empty(output.GetInts("edges", 2));
    Assert.Empty(output.GetInts("face", 1));
    Assert.Empty(output.GetInts("local_edge", 1));
    Assert.Empty(output.Warnings);
  }
}
