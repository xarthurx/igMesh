#nullable enable

using System.Linq;
using Gsp;
using Xunit;

namespace IgMesh.Tests;

public class MixedStorageTests {
  [Fact]
  public void CentroidGeneratedTrianglePackingKeepsTheMixedPyramid() {
    Bundle input = TriangleInput(MeshFixtures.MixedSquarePyramid());
    Assert.Equal(6, input.Rows("F"));

    Bundle output = GspCase.Call("igmesh.centroid", "mixed_storage_split", input);
    Bundle explicitOutput = Native.Call(
        "igmesh.centroid", MeshFixtures.MixedSquarePyramidTriangles());
    double[] center = output.GetDoubles("center", 3);

    Assert.Equal(new[] { 0.0, 0.0, 0.25 }, center);
    Assert.Equal(4.0 / 3.0, output.GetDouble("volume"), 12);
    Assert.Equal(explicitOutput.GetDoubles("center", 3), center);
    Assert.Equal(explicitOutput.GetDouble("volume"), output.GetDouble("volume"));
    Assert.Equal(explicitOutput.Warnings, output.Warnings);
    Assert.Empty(output.Warnings);
  }

  [Fact]
  public void VertexNormalsGeneratedTrianglePackingMatchesExplicitTriangles() {
    Bundle output = GspCase.Call(
        "igmesh.vertex_normals", "mixed_storage_split",
        TriangleInput(MeshFixtures.MixedSquarePyramid()));
    Bundle explicitOutput = Native.Call(
        "igmesh.vertex_normals", MeshFixtures.MixedSquarePyramidTriangles());

    Assert.Equal(explicitOutput.GetDoubles("normals", 3), output.GetDoubles("normals", 3));
    Assert.Equal(explicitOutput.Warnings, output.Warnings);
    Assert.Empty(output.Warnings);
  }

  [Fact]
  public void CornerNormalsGeneratedTrianglePackingMatchesExplicitTriangles() {
    Bundle output = GspCase.Call(
        "igmesh.corner_normals", "mixed_storage_split",
        TriangleInput(MeshFixtures.MixedSquarePyramid()).Add("threshold", 0.0));
    Bundle explicitOutput = Native.Call(
        "igmesh.corner_normals",
        MeshFixtures.MixedSquarePyramidTriangles().Add("threshold", 0.0));

    for (int corner = 0; corner < 3; corner++) {
      string name = $"corner{corner}";
      Assert.Equal(explicitOutput.GetDoubles(name, 3), output.GetDoubles(name, 3));
    }
    Assert.Equal(explicitOutput.Warnings, output.Warnings);
    Assert.Empty(output.Warnings);
  }

  [Fact]
  public void EdgeNormalsGeneratedTrianglePackingMatchesExplicitTriangles() {
    Bundle output = GspCase.Call(
        "igmesh.edge_normals", "mixed_storage_split",
        TriangleInput(MeshFixtures.MixedSquarePyramid()).Add("weighting", 1));
    Bundle explicitOutput = Native.Call(
        "igmesh.edge_normals",
        MeshFixtures.MixedSquarePyramidTriangles().Add("weighting", 1));

    Assert.Equal(explicitOutput.GetDoubles("edge_normals", 3),
                 output.GetDoubles("edge_normals", 3));
    Assert.Equal(explicitOutput.GetInts("edges", 2), output.GetInts("edges", 2));
    Assert.Equal(explicitOutput.GetInts("edge_map", 3), output.GetInts("edge_map", 3));
    Assert.Equal(explicitOutput.Warnings, output.Warnings);
    Assert.Empty(output.Warnings);
  }

  [Fact]
  public void GaussianCurvatureGeneratedTrianglePackingMatchesExplicitTriangles() {
    Bundle output = GspCase.Call(
        "igmesh.gaussian_curvature", "mixed_storage_split",
        TriangleInput(MeshFixtures.MixedSquarePyramid()));
    Bundle explicitOutput = Native.Call(
        "igmesh.gaussian_curvature", MeshFixtures.MixedSquarePyramidTriangles());

    Assert.Equal(explicitOutput.GetDoubles("K", 1), output.GetDoubles("K", 1));
    Assert.Equal(4.0 * System.Math.PI, output.GetDoubles("K", 1).Sum(), 12);
    Assert.Equal(explicitOutput.Warnings, output.Warnings);
    Assert.Empty(output.Warnings);
  }

  [Fact]
  public void VertexTriangleAdjacencyGeneratedTrianglePackingMatchesExplicitTriangles() {
    Bundle output = GspCase.Call(
        "igmesh.vertex_triangle_adjacency", "mixed_storage_split",
        TriangleInput(MeshFixtures.MixedSquarePyramid()));
    Bundle explicitOutput = Native.Call(
        "igmesh.vertex_triangle_adjacency", MeshFixtures.MixedSquarePyramidTriangles());

    AssertRaggedEqual(explicitOutput.GetRaggedInts("face"),
                      output.GetRaggedInts("face"));
    AssertRaggedEqual(explicitOutput.GetRaggedInts("corner"),
                      output.GetRaggedInts("corner"));
    Assert.Equal(explicitOutput.Warnings, output.Warnings);
    Assert.Empty(output.Warnings);
  }

  [Fact]
  public void BoundaryLoopsGeneratedTrianglePackingMatchesExplicitTriangles() {
    Bundle output = GspCase.Call(
        "igmesh.boundary_loops", "mixed_quad_triangle_split",
        TriangleInput(MixedQuadAndTriangle()));
    Bundle explicitOutput = Native.Call(
        "igmesh.boundary_loops", MixedQuadAndTriangleTriangles());
    int[][] loops = output.GetRaggedInts("loops");

    Assert.Equal(2, loops.Length);
    Assert.Equal(new[] { 0, 1, 2, 3 }, loops[0]);
    Assert.Equal(new[] { 4, 5, 6 }, loops[1]);
    AssertRaggedEqual(explicitOutput.GetRaggedInts("loops"), loops);
    Assert.Equal(explicitOutput.Warnings, output.Warnings);
    Assert.Empty(output.Warnings);
  }

  [Fact]
  public void BoundaryEdgesGeneratedTrianglePackingMatchesExplicitTriangles() {
    Bundle output = GspCase.Call(
        "igmesh.boundary_edges", "mixed_quad_triangle_split",
        TriangleInput(MixedQuadAndTriangle()));
    Bundle explicitOutput = Native.Call(
        "igmesh.boundary_edges", MixedQuadAndTriangleTriangles());

    Assert.Equal(7, output.Rows("edges"));
    Assert.Equal(explicitOutput.GetInts("edges", 2), output.GetInts("edges", 2));
    Assert.Equal(explicitOutput.GetInts("face", 1), output.GetInts("face", 1));
    Assert.Equal(explicitOutput.GetInts("local_edge", 1),
                 output.GetInts("local_edge", 1));
    Assert.Equal(explicitOutput.Warnings, output.Warnings);
    Assert.Empty(output.Warnings);
  }

  private static Bundle TriangleInput(Bundle mixedStorageMesh) {
    double[] vertices = mixedStorageMesh.GetDoubles("V", 3);
    int[] quads = mixedStorageMesh.GetInts("F", 4);
    int[] faces = MeshFacePacking.PackQuadRows(
        quads, MeshFaces.Triangles, out int columns);
    Assert.Equal(3, columns);
    return MeshFixtures.Mesh(
        vertices, vertices.Length / 3, faces, faces.Length / columns, columns);
  }

  private static Bundle MixedQuadAndTriangle() => MeshFixtures.Mesh(
      MixedQuadTriangleVertices(), 7,
      new[] { 0, 1, 2, 3, 4, 5, 6, 6 }, 2, 4);

  private static Bundle MixedQuadAndTriangleTriangles() => MeshFixtures.Mesh(
      MixedQuadTriangleVertices(), 7,
      new[] { 0, 1, 2, 0, 2, 3, 4, 5, 6 }, 3, 3);

  private static double[] MixedQuadTriangleVertices() => new[] {
    0.0, 0.0, 0.0,
    1.0, 0.0, 0.0,
    1.0, 1.0, 0.0,
    0.0, 1.0, 0.0,
    3.0, 0.0, 0.0,
    4.0, 0.0, 0.0,
    3.0, 1.0, 0.0
  };

  private static void AssertRaggedEqual(int[][] expected, int[][] actual) {
    Assert.Equal(expected.Length, actual.Length);
    for (int row = 0; row < expected.Length; row++) {
      Assert.Equal(expected[row], actual[row]);
    }
  }
}
