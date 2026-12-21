#nullable enable

using System;
using System.Linq;
using Gsp;
using Xunit;

namespace IgMesh.Tests;

public class ScalarTests {
  [Fact]
  public void ClosedMixedPyramidReturnsItsAnalyticCentroidAndVolume() {
    Bundle output = GspCase.Call(
        "igmesh.centroid", "mixed_pyramid", MeshFixtures.MixedSquarePyramidTriangles());
    double[] center = output.GetDoubles("center", 3);

    Assert.Equal(1, center.Length / 3);
    Assert.Equal(0.0, center[0], 12);
    Assert.Equal(0.0, center[1], 12);
    Assert.Equal(0.25, center[2], 12);
    Assert.Equal(4.0 / 3.0, output.GetDouble("volume"), 12);
    Assert.Empty(output.Warnings);
  }

  [Fact]
  public void ReversingEveryFaceReversesTheSignedVolume() {
    Bundle mesh = MeshFixtures.MixedSquarePyramidTriangles();
    int[] faces = mesh.GetInts("F", 3);
    for (int face = 0; face < faces.Length / 3; face++) {
      int offset = face * 3;
      (faces[offset + 1], faces[offset + 2]) =
          (faces[offset + 2], faces[offset + 1]);
    }
    Bundle reversed = MeshFixtures.Mesh(
        mesh.GetDoubles("V", 3), 5, faces, 6, 3);
    Bundle output = GspCase.Call("igmesh.centroid", "reversed_winding", reversed);
    double[] center = output.GetDoubles("center", 3);

    Assert.Equal(0.0, center[0], 12);
    Assert.Equal(0.0, center[1], 12);
    Assert.Equal(0.25, center[2], 12);
    Assert.Equal(-4.0 / 3.0, output.GetDouble("volume"), 12);
    Assert.Empty(output.Warnings);
  }

  [Fact]
  public void LargeDynamicRangeTetrahedronKeepsItsBaseAndVolume() {
    const double extent = 1e15;
    Bundle input = MeshFixtures.Mesh(
        new double[] {
          0, 0, 0,
          1, 0, 0,
          0, 1, 0,
          extent, extent, extent
        }, 4,
        new[] { 1, 2, 3, 0, 3, 2, 0, 1, 3, 0, 2, 1 }, 4, 3);
    Bundle output = GspCase.Call(
        "igmesh.centroid", "supported_range_tetrahedron", input);
    double[] center = output.GetDoubles("center", 3);
    double expectedCenter = (extent + 1.0) / 4.0;
    double expectedVolume = extent / 6.0;

    Assert.Equal(3, center.Length);
    foreach (double coordinate in center) {
      Assert.InRange(Math.Abs(coordinate / expectedCenter - 1.0), 0.0, 1e-12);
    }
    Assert.InRange(
        Math.Abs(output.GetDouble("volume") / expectedVolume - 1.0), 0.0, 1e-12);
    Assert.Empty(output.Warnings);
  }

  [Fact]
  public void OpenCentroidAndVolumeAreUndefined() {
    Bundle input = MeshFixtures.Mesh(
        new double[] { 0, 0, 0, 1, 0, 0, 0, 1, 0 }, 3,
        new[] { 0, 1, 2 }, 1, 3);
    Bundle output = GspCase.Call("igmesh.centroid", "open_triangle", input);

    Assert.All(output.GetDoubles("center", 3), value => Assert.True(double.IsNaN(value)));
    Assert.True(double.IsNaN(output.GetDouble("volume")));
    Assert.Equal(new[] {
      "centroid: 1 center and 1 volume are undefined because the surface has 3 boundary edges."
    }, output.Warnings);
  }

  [Fact]
  public void ChangingFacesWithFixedVerticesChangesTheCachedTopologyResult() {
    Bundle closed = MeshFixtures.MixedSquarePyramidTriangles();
    int[] openFaces = closed.GetInts("F", 3).Take(15).ToArray();
    Bundle open = MeshFixtures.Mesh(
        closed.GetDoubles("V", 3), 5, openFaces, 5, 3);
    Bundle output = GspCase.Call("igmesh.centroid", "open_same_vertices", open);

    Assert.All(output.GetDoubles("center", 3), value => Assert.True(double.IsNaN(value)));
    Assert.True(double.IsNaN(output.GetDouble("volume")));
    Assert.Equal(new[] {
      "centroid: 1 center and 1 volume are undefined because the surface has 3 boundary edges."
    }, output.Warnings);
  }

  [Fact]
  public void EmptyCentroidHasZeroVolumeAndUndefinedCenter() {
    Bundle input = MeshFixtures.Mesh(
        new double[] { 0, 0, 0, 1, 0, 0, 0, 1, 0 }, 3,
        Array.Empty<int>(), 0, 3);
    Bundle output = GspCase.Call("igmesh.centroid", "empty_faces", input);

    Assert.All(output.GetDoubles("center", 3), value => Assert.True(double.IsNaN(value)));
    Assert.Equal(0.0, output.GetDouble("volume"));
    Assert.Equal(new[] {
      "centroid: 1 center is undefined because the mesh has no faces."
    }, output.Warnings);
  }

  [Fact]
  public void ClosedZeroVolumeCentroidIsUndefined() {
    Bundle input = MeshFixtures.Mesh(
        new double[] { 0, 0, 0, 1, 0, 0, 0, 1, 0, 1, 1, 0 }, 4,
        new[] { 1, 2, 3, 0, 3, 2, 0, 1, 3, 0, 2, 1 }, 4, 3);
    // This closed tetrahedron is exactly planar, so its signed volume is zero.
    Bundle output = GspCase.Call("igmesh.centroid", "zero_volume", input, stable: false);

    Assert.All(output.GetDoubles("center", 3), value => Assert.True(double.IsNaN(value)));
    Assert.Equal(0.0, output.GetDouble("volume"));
    Assert.Equal(new[] {
      "centroid: 1 center is undefined because the closed surface has zero signed volume."
    }, output.Warnings);
  }

  [Fact]
  public void NonmanifoldVertexMakesTheSolidCentroidUndefined() {
    Bundle output = GspCase.Call(
        "igmesh.centroid", "nonmanifold_vertex", MeshFixtures.TwoTetrahedraSharingVertex());

    Assert.All(output.GetDoubles("center", 3), value => Assert.True(double.IsNaN(value)));
    Assert.True(double.IsNaN(output.GetDouble("volume")));
    Assert.Equal(new[] {
      "centroid: 1 center and 1 volume are undefined because the surface has 1 vertex with disconnected or non-cyclic incident triangle links."
    }, output.Warnings);
  }

  [Fact]
  public void NonmanifoldEdgeUsesSingularWarningText() {
    Bundle input = MeshFixtures.Mesh(
        new double[] {
          0, 0, 0, 1, 0, 0, 0, 1, 0, 0, -1, 0, 0, 0, 1
        }, 5,
        new[] { 0, 1, 2, 0, 1, 3, 0, 1, 4 }, 3, 3);
    Bundle output = GspCase.Call("igmesh.centroid", "nonmanifold_edge", input);

    Assert.All(output.GetDoubles("center", 3), value => Assert.True(double.IsNaN(value)));
    Assert.True(double.IsNaN(output.GetDouble("volume")));
    Assert.Equal(new[] {
      "centroid: 1 center and 1 volume are undefined because the surface has 6 boundary edges.",
      "centroid: 1 center and 1 volume are undefined because the surface has 1 edge with more than two incident sides.",
      "centroid: 1 center and 1 volume are undefined because the surface has 2 vertices with disconnected or non-cyclic incident triangle links."
    }, output.Warnings);
  }

  [Fact]
  public void SharedEdgeWithSameDirectionUsesSingularWarningText() {
    Bundle input = MeshFixtures.Mesh(
        new double[] { 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, -1, 0 }, 4,
        new[] { 0, 1, 2, 0, 1, 3 }, 2, 3);
    Bundle output = GspCase.Call("igmesh.centroid", "same_direction_edge", input);

    Assert.All(output.GetDoubles("center", 3), value => Assert.True(double.IsNaN(value)));
    Assert.True(double.IsNaN(output.GetDouble("volume")));
    Assert.Equal(new[] {
      "centroid: 1 center and 1 volume are undefined because the surface has 4 boundary edges.",
      "centroid: 1 center and 1 volume are undefined because the surface has 1 shared edge with the same direction."
    }, output.Warnings);
  }

  [Fact]
  public void FaceBarycentersReturnOneMeanForEachMixedInputFace() {
    Bundle output = GspCase.Call(
        "igmesh.face_barycenters", "mixed_pyramid", MeshFixtures.MixedSquarePyramid());
    double[] values = output.GetDoubles("barycenters", 3);
    double[,] expected = {
      { 0, 0, 0 },
      { 0, -2.0 / 3.0, 1.0 / 3.0 }, { 2.0 / 3.0, 0, 1.0 / 3.0 },
      { 0, 2.0 / 3.0, 1.0 / 3.0 }, { -2.0 / 3.0, 0, 1.0 / 3.0 }
    };

    Assert.Equal(5, values.Length / 3);
    for (int row = 0; row < expected.GetLength(0); row++) {
      for (int axis = 0; axis < 3; axis++) {
        Assert.Equal(expected[row, axis], values[3 * row + axis], 12);
      }
    }
    Assert.Empty(output.Warnings);
  }

  [Fact]
  public void DegenerateTriangleStillHasAnArithmeticBarycenter() {
    Bundle output = GspCase.Call(
        "igmesh.face_barycenters", "degenerate_triangle",
        MeshFixtures.MixedSquarePyramidWithDegenerateTriangle());
    double[] values = output.GetDoubles("barycenters", 3);

    Assert.Equal(6, values.Length / 3);
    Assert.Equal(0.0, values[15], 12);
    Assert.Equal(-1.0, values[16], 12);
    Assert.Equal(0.0, values[17], 12);
    Assert.Empty(output.Warnings);
  }

  [Fact]
  public void FaceBarycentersReturnNoRowsForEmptyFaces() {
    Bundle input = MeshFixtures.Mesh(
        new double[] { 0, 0, 0 }, 1, Array.Empty<int>(), 0, 3);
    Bundle output = GspCase.Call("igmesh.face_barycenters", "empty_faces", input);

    Assert.Empty(output.GetDoubles("barycenters", 3));
    Assert.Empty(output.Warnings);
  }

  [Fact]
  public void VertexToFaceRemapKeepsAConstantFieldOnMixedFaces() {
    Bundle input = MeshFixtures.MixedSquarePyramid().Add(
        "vertex_values", new[] { 7.0, 7.0, 7.0, 7.0, 7.0 }, 5, 1);
    Bundle output = GspCase.Call("igmesh.vertex_to_face_values", "constant_field", input);

    Assert.Equal(new[] { 7.0, 7.0, 7.0, 7.0, 7.0 },
                 output.GetDoubles("face_values", 1));
    Assert.Empty(output.Warnings);
  }

  [Fact]
  public void VertexToFaceRemapAveragesEachMixedInputFace() {
    Bundle input = MeshFixtures.MixedSquarePyramid().Add(
        "vertex_values", new[] { 0.0, 1.0, 2.0, 3.0, 4.0 }, 5, 1);
    Bundle output = GspCase.Call("igmesh.vertex_to_face_values", "nonconstant_field", input);

    double[] expected = { 1.5, 5.0 / 3.0, 7.0 / 3.0, 3, 7.0 / 3.0 };
    double[] actual = output.GetDoubles("face_values", 1);
    Assert.Equal(expected.Length, actual.Length);
    for (int i = 0; i < expected.Length; i++) {
      Assert.Equal(expected[i], actual[i], 12);
    }
    Assert.Empty(output.Warnings);
  }

  [Fact]
  public void VertexToFaceRemapMarksFacesWithNonfiniteSourceValuesUndefined() {
    Bundle input = MeshFixtures.MixedSquarePyramid().Add(
        "vertex_values", new[] { 0.0, 1.0, 2.0, 3.0, double.NaN }, 5, 1);
    Bundle output = GspCase.Call("igmesh.vertex_to_face_values", "nonfinite_values", input);
    double[] actual = output.GetDoubles("face_values", 1);

    Assert.True(double.IsFinite(actual[0]));
    Assert.All(actual.Skip(1), value => Assert.True(double.IsNaN(value)));
    Assert.Equal(new[] {
      "vertex_to_face_values: 4 face values are undefined because a referenced vertex value is nonfinite."
    }, output.Warnings);
  }

  [Fact]
  public void VertexToFaceRemapReturnsNoRowsForEmptyFaces() {
    Bundle input = MeshFixtures.Mesh(
        new double[] { 0, 0, 0, 1, 0, 0 }, 2, Array.Empty<int>(), 0, 3)
        .Add("vertex_values", new[] { 2.0, 4.0 }, 2, 1);
    Bundle output = GspCase.Call("igmesh.vertex_to_face_values", "empty_faces", input);

    Assert.Empty(output.GetDoubles("face_values", 1));
    Assert.Empty(output.Warnings);
  }

  [Fact]
  public void FaceToVertexRemapUsesUniformIncidenceAndDuplicatesQuadValues() {
    Bundle input = MeshFixtures.MixedSquarePyramid().Add(
        "face_values", new[] { 10.0, 20.0, 30.0, 40.0, 50.0 }, 5, 1);
    Bundle output = GspCase.Call("igmesh.face_to_vertex_values", "mixed_face_values", input);
    double[] actual = output.GetDoubles("vertex_values", 1);
    double[] expected = { 80.0 / 3.0, 20, 80.0 / 3.0, 100.0 / 3.0, 35 };

    Assert.Equal(expected.Length, actual.Length);
    for (int i = 0; i < expected.Length; i++) {
      Assert.Equal(expected[i], actual[i], 12);
    }
    Assert.Empty(output.Warnings);
  }

  [Fact]
  public void FaceToVertexRemapKeepsConstantValuesAndMarksAnUnusedVertexUndefined() {
    Bundle mesh = MeshFixtures.MixedSquarePyramid();
    double[] vertices = mesh.GetDoubles("V", 3).Concat(new[] { 3.0, 3.0, 0.0 }).ToArray();
    Bundle input = MeshFixtures.Mesh(
        vertices, 6, mesh.GetInts("F", 4), 5, 4)
        .Add("face_values", new[] { 3.0, 3.0, 3.0, 3.0, 3.0 }, 5, 1);
    Bundle output = GspCase.Call("igmesh.face_to_vertex_values", "constant_with_isolated", input);
    double[] actual = output.GetDoubles("vertex_values", 1);

    Assert.Equal(6, actual.Length);
    Assert.All(actual.Take(5), value => Assert.Equal(3.0, value, 12));
    Assert.True(double.IsNaN(actual[5]));
    Assert.Equal(new[] {
      "face_to_vertex_values: 1 vertex value is undefined because the vertex has no incident face."
    }, output.Warnings);
  }

  [Fact]
  public void FaceToVertexRemapMarksVerticesTouchedByNonfiniteFaceValuesUndefined() {
    Bundle input = MeshFixtures.MixedSquarePyramid().Add(
        "face_values", new[] { double.NaN, 20.0, 30.0, 40.0, 50.0 }, 5, 1);
    Bundle output = GspCase.Call("igmesh.face_to_vertex_values", "nonfinite_face_values", input);
    double[] actual = output.GetDoubles("vertex_values", 1);

    Assert.All(actual.Take(4), value => Assert.True(double.IsNaN(value)));
    Assert.Equal(35.0, actual[4], 12);
    Assert.Equal(new[] {
      "face_to_vertex_values: 4 vertex values are undefined because an incident source face value is nonfinite."
    }, output.Warnings);
  }

  [Fact]
  public void FaceToVertexRemapMarksEveryVertexUndefinedWhenThereAreNoFaces() {
    Bundle input = MeshFixtures.Mesh(
        new double[] { 0, 0, 0, 1, 0, 0, 0, 1, 0 }, 3,
        Array.Empty<int>(), 0, 3)
        .Add("face_values", Array.Empty<double>(), 0, 1);
    Bundle output = GspCase.Call("igmesh.face_to_vertex_values", "empty_faces", input);

    Assert.All(output.GetDoubles("vertex_values", 1), value => Assert.True(double.IsNaN(value)));
    Assert.Equal(new[] {
      "face_to_vertex_values: 3 vertex values are undefined because the vertex has no incident face."
    }, output.Warnings);
  }
}
