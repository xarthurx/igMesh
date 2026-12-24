#nullable enable

using System;
using System.Linq;
using Gsp;
using Xunit;

namespace IgMesh.Tests;

public class CurvatureTests {
  [Fact]
  public void ClosedMixedPyramidHasFourPiTotalAngleDefect() {
    Bundle output = GspCase.Call(
        "igmesh.gaussian_curvature", "mixed_pyramid",
        MeshFixtures.MixedSquarePyramidTriangles());
    double[] curvature = output.GetDoubles("K", 1);

    Assert.Equal(5, curvature.Length);
    Assert.All(curvature, value => Assert.True(double.IsFinite(value)));
    Assert.Equal(4.0 * Math.PI, curvature.Sum(), 12);
    Assert.Empty(output.Warnings);
  }

  [Fact]
  public void ClosedTetrahedronNearTheSupportedCoordinateScaleHasFourPiDefect() {
    Bundle input = MeshFixtures.Mesh(
        new double[] {
          1e15 - 2, 1e15 - 2, 1e15 - 2,
          1e15, 1e15 - 2, 1e15 - 2,
          1e15 - 2, 1e15, 1e15 - 2,
          1e15 - 2, 1e15 - 2, 1e15
        }, 4,
        new[] { 0, 2, 1, 0, 1, 3, 1, 2, 3, 2, 0, 3 }, 4, 3);
    // At 1e15, one ULP is 0.125 and changes these length-2 edges enough to alter face angles.
    Bundle output = GspCase.Call(
        "igmesh.gaussian_curvature", "translated_tetrahedron", input,
        stable: false);
    double[] curvature = output.GetDoubles("K", 1);

    Assert.Equal(4, curvature.Length);
    Assert.All(curvature, value => Assert.True(double.IsFinite(value)));
    Assert.Equal(4.0 * Math.PI, curvature.Sum(), 12);
    Assert.Empty(output.Warnings);
  }

  [Fact]
  public void ScalingVerticesWithFixedFacesKeepsAngleDefect() {
    Bundle mesh = MeshFixtures.MixedSquarePyramidTriangles();
    double[] scaledVertices = mesh.GetDoubles("V", 3).Select(value => value * 2).ToArray();
    Bundle scaled = MeshFixtures.Mesh(
        scaledVertices, 5, mesh.GetInts("F", 3), 6, 3);
    double[] baseK = GspCase.Call(
        "igmesh.gaussian_curvature", "mixed_pyramid", mesh).GetDoubles("K", 1);
    double[] scaledK = GspCase.Call(
        "igmesh.gaussian_curvature", "scaled_vertices", scaled).GetDoubles("K", 1);

    Assert.Equal(baseK, scaledK);
    Assert.Equal(4.0 * Math.PI, scaledK.Sum(), 12);
  }

  [Fact]
  public void ChangingFacesWithFixedVerticesKeepsAngleDefect() {
    Bundle input = MeshFixtures.MixedSquarePyramidAlternateTriangles();
    double[] curvature = GspCase.Call(
        "igmesh.gaussian_curvature", "alternate_diagonal", input)
        .GetDoubles("K", 1);

    Assert.Equal(5, curvature.Length);
    Assert.All(curvature, value => Assert.True(double.IsFinite(value)));
    Assert.Equal(4.0 * Math.PI, curvature.Sum(), 12);
  }

  [Fact]
  public void FlatGridKeepsInteriorDefectAndMarksBoundaryUndefined() {
    Bundle output = GspCase.Call(
        "igmesh.gaussian_curvature", "flat_grid_boundary",
        MeshFixtures.TriangleGrid(cells: 2));
    double[] curvature = output.GetDoubles("K", 1);

    Assert.Equal(9, curvature.Length);
    Assert.Equal(0.0, curvature[4], 12);
    for (int vertex = 0; vertex < curvature.Length; vertex++) {
      if (vertex == 4) {
        continue;
      }
      Assert.True(double.IsNaN(curvature[vertex]));
    }
    Assert.Equal(new[] {
      "gaussian_curvature: 8 curvature values are undefined at boundary vertices."
    }, output.Warnings);
  }

  [Fact]
  public void DegenerateMixedTriangleDoesNotChangeOtherPyramidVertices() {
    // The collinear triangle is an exact degeneracy, so this case skips the one ULP stability check.
    Bundle output = GspCase.Call(
        "igmesh.gaussian_curvature", "mixed_pyramid_degenerate_triangle",
        MeshFixtures.MixedSquarePyramidTrianglesWithDegenerateTriangle(), stable: false);
    double[] curvature = output.GetDoubles("K", 1);

    Assert.Equal(6, curvature.Length);
    Assert.True(double.IsNaN(curvature[0]));
    Assert.True(double.IsNaN(curvature[1]));
    Assert.All(curvature.Skip(2).Take(3), value => Assert.True(double.IsFinite(value)));
    Assert.True(double.IsNaN(curvature[5]));
    Assert.Equal(new[] {
      "gaussian_curvature: 3 curvature values are undefined at vertices that touch a zero-area triangle."
    }, output.Warnings);
  }

  [Fact]
  public void NonmanifoldEdgeAndLinkValuesAreUndefined() {
    Bundle edgeInput = MeshFixtures.ThreeTrianglesOnOneEdge();
    Bundle edgeOutput = GspCase.Call("igmesh.gaussian_curvature", "nonmanifold_edge", edgeInput);
    double[] edgeCurvature = edgeOutput.GetDoubles("K", 1);

    Assert.Equal(5, edgeCurvature.Length);
    Assert.All(edgeCurvature, value => Assert.True(double.IsNaN(value)));
    Assert.Equal(new[] {
      "gaussian_curvature: 2 curvature values are undefined at vertices that touch an edge with more than two incident triangles.",
      "gaussian_curvature: 2 curvature values are undefined at vertices with disconnected or non-cyclic incident triangle links.",
      "gaussian_curvature: 5 curvature values are undefined at boundary vertices."
    }, edgeOutput.Warnings);

    Bundle linkOutput = GspCase.Call(
        "igmesh.gaussian_curvature", "nonmanifold_vertex_link",
        MeshFixtures.TwoTetrahedraSharingVertex());
    double[] linkCurvature = linkOutput.GetDoubles("K", 1);
    Assert.Equal(7, linkCurvature.Length);
    Assert.True(double.IsNaN(linkCurvature[0]));
    Assert.All(linkCurvature.Skip(1), value => Assert.True(double.IsFinite(value)));
    Assert.Equal(new[] {
      "gaussian_curvature: 1 curvature value is undefined at vertices with disconnected or non-cyclic incident triangle links."
    }, linkOutput.Warnings);
  }

  [Fact]
  public void UnreferencedFiniteVertexIsUndefinedAndWarned() {
    Bundle output = GspCase.Call(
        "igmesh.gaussian_curvature", "unused_vertex",
        MeshFixtures.MixedSquarePyramidTrianglesWithUnusedVertex());
    double[] curvature = output.GetDoubles("K", 1);

    Assert.Equal(6, curvature.Length);
    Assert.All(curvature.Take(5), value => Assert.True(double.IsFinite(value)));
    Assert.True(double.IsNaN(curvature[5]));
    Assert.Equal(new[] {
      "gaussian_curvature: 1 curvature value is undefined at vertices with no incident face."
    }, output.Warnings);
  }

  [Fact]
  public void SphereCurvaturesAreNearTheReciprocalRadius() {
    const double radius = 2.0;
    Bundle input = MeshFixtures.SpherePatch(radius).Add("radius", 2);
    Bundle output = GspCase.Call(
        "igmesh.principal_curvature", "sphere_radius_2", input,
        loose: new[] { "PD1", "PD2" });
    double first = output.GetDoubles("PV1", 1)[0];
    double second = output.GetDoubles("PV2", 1)[0];
    Assert.Equal(input.Rows("V"), output.Rows("PD1"));
    Assert.True(double.IsFinite(first));
    Assert.True(double.IsFinite(second));
    Assert.InRange(Math.Abs(Math.Abs(first) - 1.0 / radius), 0, 0.1);
    Assert.InRange(Math.Abs(Math.Abs(second) - 1.0 / radius), 0, 0.1);
  }

  [Fact]
  public void UnreferencedVerticesAreUndefinedWhileFlatDirectionsRemainValid() {
    Bundle mesh = MeshFixtures.TriangleGrid(cells: 3);
    double[] vertices = mesh.GetDoubles("V", 3).Concat(new double[] { 10, 10, 10 }).ToArray();
    int[] faces = mesh.GetInts("F", 3);
    Bundle input = MeshFixtures.Mesh(vertices, 17, faces, faces.Length / 3, 3).Add("radius", 5);
    // Both principal values are equal on this flat mesh, so each direction is not unique.
    Bundle output = GspCase.Call(
        "igmesh.principal_curvature", "flat_grid_unreferenced", input,
        loose: new[] { "PD1", "PD2" }, stable: false);
    Assert.Equal(17, output.Rows("PD1"));
    double[] first = output.GetDoubles("PV1", 1);
    double[] second = output.GetDoubles("PV2", 1);
    Assert.True(double.IsNaN(first[^1]));
    Assert.True(double.IsNaN(second[^1]));
    Assert.All(output.GetDoubles("PD1", 3).Skip(3 * 16), value => Assert.True(double.IsNaN(value)));
    Assert.All(output.GetDoubles("PD2", 3).Skip(3 * 16), value => Assert.True(double.IsNaN(value)));
    Assert.All(first.Take(16), value => Assert.InRange(Math.Abs(value), 0, 1e-8));
    Assert.All(second.Take(16), value => Assert.InRange(Math.Abs(value), 0, 1e-8));
    double[] directions1 = output.GetDoubles("PD1", 3);
    double[] directions2 = output.GetDoubles("PD2", 3);
    for (int vertex = 0; vertex < 16; vertex++) {
      double norm1 = MeshFixtures.Norm(new[] {
        directions1[3 * vertex], directions1[3 * vertex + 1], directions1[3 * vertex + 2]
      });
      double norm2 = MeshFixtures.Norm(new[] {
        directions2[3 * vertex], directions2[3 * vertex + 1], directions2[3 * vertex + 2]
      });
      double dot = directions1[3 * vertex] * directions2[3 * vertex] +
                   directions1[3 * vertex + 1] * directions2[3 * vertex + 1] +
                   directions1[3 * vertex + 2] * directions2[3 * vertex + 2];
      Assert.True(Math.Abs(norm1 - 1) <= 1e-8,
          $"vertex {vertex} PD1 direction norm was {norm1}");
      Assert.True(Math.Abs(norm2 - 1) <= 1e-8,
          $"vertex {vertex} PD2 direction norm was {norm2}");
      Assert.True(Math.Abs(dot) <= 1e-8,
          $"vertex {vertex} principal directions had dot product {dot}");
    }
    Assert.Equal(new[] {
      "principal_curvature: 1 vertex has no incident face; its PD1, PD2, PV1, and PV2 values are undefined."
    }, output.Warnings);
  }

  [Fact]
  public void ParabolicCylinderKeepsFiniteUnequalCurvaturesAndDirections() {
    const int cells = 4;
    const int side = cells + 1;
    double[] vertices = new double[side * side * 3];
    for (int y = 0; y < side; y++) {
      for (int x = 0; x < side; x++) {
        int offset = 3 * (y * side + x);
        double u = x - 2;
        vertices[offset] = u;
        vertices[offset + 1] = y - 2;
        // The factor 0.3 keeps each pair of vertex normals away from an exact right angle.
        // libigl's tangent-plane filter keeps a neighbor only if the dot product of the normals
        // is above 0, so with z = u * u one neighbor changed with a one ULP input change.
        vertices[offset + 2] = 0.3 * u * u;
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
        faces[next++] = a;
        faces[next++] = b;
        faces[next++] = c;
        faces[next++] = a;
        faces[next++] = c;
        faces[next++] = d;
      }
    }
    Bundle input = MeshFixtures.Mesh(vertices, side * side, faces, cells * cells * 2, 3)
        .Add("radius", 5);
    Bundle output = GspCase.Call("igmesh.principal_curvature", "parabolic_cylinder", input);

    const int center = 2 * side + 2;
    double first = output.GetDoubles("PV1", 1)[center];
    double second = output.GetDoubles("PV2", 1)[center];
    Assert.True(double.IsFinite(first));
    Assert.True(double.IsFinite(second));
    Assert.NotEqual(first, second);
    double[] firstDirection = output.GetDoubles("PD1", 3).Skip(3 * center).Take(3).ToArray();
    double[] secondDirection = output.GetDoubles("PD2", 3).Skip(3 * center).Take(3).ToArray();
    Assert.InRange(Math.Abs(MeshFixtures.Norm(firstDirection) - 1), 0, 1e-8);
    Assert.InRange(Math.Abs(MeshFixtures.Norm(secondDirection) - 1), 0, 1e-8);
    Assert.InRange(Math.Abs(firstDirection[0] * secondDirection[0] +
                            firstDirection[1] * secondDirection[1] +
                            firstDirection[2] * secondDirection[2]), 0, 1e-8);
    AssertCanonicalDirectionSigns(output.GetDoubles("PD1", 3));
    AssertCanonicalDirectionSigns(output.GetDoubles("PD2", 3));
    Assert.Empty(output.Warnings);
  }

  [Fact]
  public void CubeWithRightAngleEdgesWarnsAboutUnreliableCurvature() {
    Bundle input = MeshFixtures.WeldedCubeTriangles(cells: 3).Add("radius", 2);
    Assert.Equal(56, input.Rows("V"));
    // Exact 90-degree normal pairs sit on libigl's dot-product boundary. A one-ULP change can cross it.
    Bundle output = GspCase.Call(
        "igmesh.principal_curvature", "cube_right_angle_edges", input, stable: false);

    int count = CountLargeTurnVertices(input, 2, output);
    Assert.True(count >= 24, $"the warning count was {count}, but it must include 24 face vertices");
    Assert.Single(output.Warnings);
    Assert.Equal(LargeTurnWarning(count), output.Warnings[0]);

    double[] vertices = input.GetDoubles("V", 3);
    double[] first = output.GetDoubles("PV1", 1);
    double[] second = output.GetDoubles("PV2", 1);
    int flatFaceVertices = 0;
    for (int vertex = 0; vertex < input.Rows("V"); vertex++) {
      int offset = 3 * vertex;
      int boundaryCoordinates = 0;
      for (int axis = 0; axis < 3; axis++) {
        boundaryCoordinates += vertices[offset + axis] == 0.0 ||
                               vertices[offset + axis] == 1.0 ? 1 : 0;
      }
      if (boundaryCoordinates != 1) {
        continue;
      }
      flatFaceVertices++;
      Assert.InRange(Math.Abs(first[vertex]), 0, 1e-9);
      Assert.InRange(Math.Abs(second[vertex]), 0, 1e-9);
    }
    Assert.Equal(24, flatFaceVertices);

    Bundle rotated = MeshFixtures.WeldedCubeTriangles(cells: 3, rotationRadians: 0.7)
        .Add("radius", 2);
    Bundle rotatedOutput = Native.Call("igmesh.principal_curvature", rotated);
    int rotatedCount = CountLargeTurnVertices(rotated, 2, rotatedOutput);
    Assert.Equal(count, rotatedCount);
    Assert.Single(rotatedOutput.Warnings);
    Assert.Equal(LargeTurnWarning(count), rotatedOutput.Warnings[0]);
  }

  [Fact]
  public void LargeFlatGridKeepsZeroCurvaturesAndUnitDirections() {
    const double scale = 1e160;
    Bundle input = MeshFixtures.TriangleGrid(cells: 3, scale: scale).Add("radius", 5);
    Bundle output = GspCase.Call(
        "igmesh.principal_curvature", "flat_grid_scale_1e160", input,
        loose: new[] { "PD1", "PD2" });
    double[] first = output.GetDoubles("PV1", 1);
    double[] second = output.GetDoubles("PV2", 1);
    Assert.All(first, value => Assert.True(double.IsFinite(value)));
    Assert.All(second, value => Assert.True(double.IsFinite(value)));
    Assert.All(first, value => Assert.InRange(Math.Abs(value), 0, 1e-170));
    Assert.All(second, value => Assert.InRange(Math.Abs(value), 0, 1e-170));

    double[] directions1 = output.GetDoubles("PD1", 3);
    double[] directions2 = output.GetDoubles("PD2", 3);
    for (int vertex = 0; vertex < first.Length; vertex++) {
      double norm1 = MeshFixtures.Norm(directions1.Skip(3 * vertex).Take(3).ToArray());
      double norm2 = MeshFixtures.Norm(directions2.Skip(3 * vertex).Take(3).ToArray());
      Assert.InRange(Math.Abs(norm1 - 1), 0, 1e-8);
      Assert.InRange(Math.Abs(norm2 - 1), 0, 1e-8);
    }
    Assert.Empty(output.Warnings);
  }

  [Fact]
  public void CurvatureKeepsSmallGeometryWithALargeOffset() {
    Bundle grid = MeshFixtures.TriangleGrid(cells: 3, scale: 1e-100);
    double[] vertices = grid.GetDoubles("V", 3);
    for (int index = 2; index < vertices.Length; index += 3) {
      vertices[index] = 1e308;
    }
    Bundle input = MeshFixtures.Mesh(
        vertices, checked((int)grid.Rows("V")), grid.GetInts("F", 3),
        checked((int)grid.Rows("F")), 3).Add("radius", 5);
    // This exact flat plane has equal principal values, so its directions are not unique. The offset makes one ULP larger than its extent.
    Bundle output = GspCase.Call(
        "igmesh.principal_curvature", "tiny_grid_large_z_offset", input,
        loose: new[] { "PD1", "PD2" }, stable: false);

    double[] first = output.GetDoubles("PV1", 1);
    double[] second = output.GetDoubles("PV2", 1);
    Assert.All(first, value => Assert.True(double.IsFinite(value)));
    Assert.All(second, value => Assert.True(double.IsFinite(value)));
    Assert.All(first, value => Assert.InRange(Math.Abs(value), 0, 1e90));
    Assert.All(second, value => Assert.InRange(Math.Abs(value), 0, 1e90));
    Assert.All(output.GetDoubles("PD1", 3), value => Assert.True(double.IsFinite(value)));
    Assert.All(output.GetDoubles("PD2", 3), value => Assert.True(double.IsFinite(value)));
    Assert.Empty(output.Warnings);
  }

  [Fact]
  public void DisconnectedCurvatureComponentsUseIndependentScales() {
    Bundle tiny = MeshFixtures.TriangleGrid(cells: 3, scale: 1.0);
    Bundle large = MeshFixtures.TriangleGrid(cells: 3, scale: 1e160);
    double[] vertices = tiny.GetDoubles("V", 3)
        .Concat(large.GetDoubles("V", 3)).ToArray();
    int[] tinyFaces = tiny.GetInts("F", 3);
    int offset = checked((int)tiny.Rows("V"));
    int[] faces = tinyFaces.Concat(large.GetInts("F", 3)
        .Select(index => index + offset)).ToArray();
    Bundle input = MeshFixtures.Mesh(
        vertices, vertices.Length / 3, faces, faces.Length / 3, 3).Add("radius", 5);
    // Both disconnected components are flat, so their principal directions are not unique.
    Bundle output = GspCase.Call(
        "igmesh.principal_curvature", "unit_and_1e160_components", input,
        loose: new[] { "PD1", "PD2" }, stable: false);

    Assert.All(output.GetDoubles("PV1", 1), value => Assert.True(double.IsFinite(value)));
    Assert.All(output.GetDoubles("PV2", 1), value => Assert.True(double.IsFinite(value)));
    Assert.All(output.GetDoubles("PV1", 1), value => Assert.InRange(Math.Abs(value), 0, 1e-150));
    Assert.All(output.GetDoubles("PV2", 1), value => Assert.InRange(Math.Abs(value), 0, 1e-150));
    double[] directions1 = output.GetDoubles("PD1", 3);
    double[] directions2 = output.GetDoubles("PD2", 3);
    Assert.All(directions1, value => Assert.True(double.IsFinite(value)));
    Assert.All(directions2, value => Assert.True(double.IsFinite(value)));
    for (int vertex = 0; vertex < directions1.Length / 3; vertex++) {
      Assert.InRange(Math.Abs(MeshFixtures.Norm(
          directions1.Skip(3 * vertex).Take(3).ToArray()) - 1), 0, 1e-8);
      Assert.InRange(Math.Abs(MeshFixtures.Norm(
          directions2.Skip(3 * vertex).Take(3).ToArray()) - 1), 0, 1e-8);
    }
    Assert.Empty(output.Warnings);
  }

  [Fact]
  public void LargeSphereCurvaturesAreRescaledToInputUnits() {
    const double scale = 1e160;
    Bundle mesh = MeshFixtures.SpherePatch(2.0);
    double[] vertices = mesh.GetDoubles("V", 3).Select(value => value * scale).ToArray();
    Bundle input = MeshFixtures.Mesh(
        vertices, vertices.Length / 3, mesh.GetInts("F", 3), checked((int)mesh.Rows("F")), 3)
        .Add("radius", 2);
    Bundle output = GspCase.Call(
        "igmesh.principal_curvature", "sphere_scale_1e160", input,
        loose: new[] { "PD1", "PD2" });
    const double expected = 0.5e-160;
    double[] first = output.GetDoubles("PV1", 1);
    double[] second = output.GetDoubles("PV2", 1);
    Assert.All(first, value => Assert.True(double.IsFinite(value)));
    Assert.All(second, value => Assert.True(double.IsFinite(value)));
    Assert.InRange(Math.Abs(Math.Abs(first[0]) / expected - 1), 0, 0.15);
    Assert.InRange(Math.Abs(Math.Abs(second[0]) / expected - 1), 0, 0.15);
  }

  [Fact]
  public void ABoundaryTriangleMarksUnsupportedNeighborhoodsUndefined() {
    Bundle input = MeshFixtures.Mesh(
        new double[] { 0, 0, 0, 1, 0, 0, 0, 1, 0 }, 3,
        new[] { 0, 1, 2 }, 1, 3).Add("radius", 5);
    Bundle output = GspCase.Call("igmesh.principal_curvature", "boundary_triangle", input);
    Assert.All(output.GetDoubles("PD1", 3), value => Assert.True(double.IsNaN(value)));
    Assert.All(output.GetDoubles("PD2", 3), value => Assert.True(double.IsNaN(value)));
    Assert.All(output.GetDoubles("PV1", 1), value => Assert.True(double.IsNaN(value)));
    Assert.All(output.GetDoubles("PV2", 1), value => Assert.True(double.IsNaN(value)));
    Assert.Equal(new[] {
      "principal_curvature: libigl marked 3 vertices as bad; their PD1, PD2, PV1, and PV2 outputs are undefined."
    }, output.Warnings);
  }

  [Fact]
  public void CurvatureReturnsEmptyArraysForAnEmptyMesh() {
    Bundle input = MeshFixtures.Mesh(Array.Empty<double>(), 0, Array.Empty<int>(), 0, 3).Add("radius", 5);
    Bundle output = GspCase.Call("igmesh.principal_curvature", "empty_mesh", input);
    Assert.Empty(output.GetDoubles("PD1", 3));
    Assert.Empty(output.GetDoubles("PD2", 3));
    Assert.Empty(output.GetDoubles("PV1", 1));
    Assert.Empty(output.GetDoubles("PV2", 1));
    Assert.Empty(output.Warnings);
  }

  [Theory]
  [InlineData(0, "radius_zero")]
  [InlineData(2147483647, "radius_int_max")]
  public void CurvatureRejectsRadiusOutsideItsRange(int radius, string caseName) {
    Bundle input = MeshFixtures.SpherePatch(2.0).Add("radius", radius);
    GspException error = GspCase.CallExpectError(
        "igmesh.principal_curvature", caseName, input, "radius");
    Assert.Equal(GspStatus.BadInput, error.Status);
  }

  [Fact]
  public void CurvatureMarksVerticesOfZeroAreaFacesUndefined() {
    Bundle input = MeshFixtures.Mesh(
        new double[] { 0, 0, 0, 1, 0, 0, 2, 0, 0 }, 3,
        new[] { 0, 1, 2 }, 1, 3).Add("radius", 5);
    Bundle output = GspCase.Call("igmesh.principal_curvature", "zero_area_face", input);
    Assert.All(output.GetDoubles("PD1", 3), value => Assert.True(double.IsNaN(value)));
    Assert.All(output.GetDoubles("PD2", 3), value => Assert.True(double.IsNaN(value)));
    Assert.All(output.GetDoubles("PV1", 1), value => Assert.True(double.IsNaN(value)));
    Assert.All(output.GetDoubles("PV2", 1), value => Assert.True(double.IsNaN(value)));
    Assert.Equal(new[] {
      "principal_curvature: skipped 1 zero-area face.",
      "principal_curvature: 3 vertices have no nonzero-area incident face; their PD1, PD2, PV1, and PV2 values are undefined."
    }, output.Warnings);
  }

  [Fact]
  public void CurvatureMarksInsufficientNeighborhoodsOnANonManifoldEdgeUndefined() {
    Bundle input = MeshFixtures.Mesh(
        new double[] { 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, -1, 0, 0, 0, 1 }, 5,
        new[] { 0, 1, 2, 1, 0, 3, 0, 1, 4 }, 3, 3).Add("radius", 5);
    Bundle output = GspCase.Call("igmesh.principal_curvature", "nonmanifold_edge", input);
    Assert.All(output.GetDoubles("PD1", 3), value => Assert.True(double.IsNaN(value)));
    Assert.All(output.GetDoubles("PD2", 3), value => Assert.True(double.IsNaN(value)));
    Assert.All(output.GetDoubles("PV1", 1), value => Assert.True(double.IsNaN(value)));
    Assert.All(output.GetDoubles("PV2", 1), value => Assert.True(double.IsNaN(value)));
    Assert.Equal(new[] {
      "principal_curvature: libigl marked 5 vertices as bad; their PD1, PD2, PV1, and PV2 outputs are undefined."
    }, output.Warnings);
  }

  private static void AssertCanonicalDirectionSigns(double[] directions) {
    double rootTwo = Math.Sqrt(2.0);
    double rootThree = Math.Sqrt(3.0);
    double rootSix = Math.Sqrt(6.0);
    for (int vertex = 0; vertex < directions.Length / 3; vertex++) {
      double[] direction = directions.Skip(3 * vertex).Take(3).ToArray();
      if (direction.All(double.IsNaN)) {
        continue;
      }
      Assert.All(direction, value => Assert.True(double.IsFinite(value)));
      Assert.InRange(Math.Abs(MeshFixtures.Norm(direction) - 1), 0, 1e-8);
      double firstDot = (direction[0] + rootTwo * direction[1] +
                         rootThree * direction[2]) / rootSix;
      if (Math.Abs(firstDot) >= 1e-3) {
        Assert.True(firstDot > 0.0,
            $"vertex {vertex} direction has a negative first reference dot product");
        continue;
      }
      double secondDot = (rootThree * direction[0] - direction[1] +
                          rootTwo * direction[2]) / rootSix;
      if (Math.Abs(secondDot) >= 1e-3) {
        Assert.True(secondDot > 0.0,
            $"vertex {vertex} direction has a negative second reference dot product");
        continue;
      }
      int canonicalAxis = Array.FindIndex(direction,
          value => Math.Abs(value) >= 0.5);
      Assert.True(canonicalAxis >= 0,
          $"vertex {vertex} direction has no component with magnitude at least 0.5");
      Assert.True(direction[canonicalAxis] > 0.0,
          $"vertex {vertex} direction has a negative canonical component");
    }
  }

  private static int CountLargeTurnVertices(Bundle mesh, int radius, Bundle output) {
    const double minimumDot = 0.01745240643728351;
    double[] vertices = mesh.GetDoubles("V", 3);
    int[] faces = mesh.GetInts("F", 3);
    int vertexCount = checked((int)mesh.Rows("V"));
    double[] principal1 = output.GetDoubles("PV1", 1);
    double[] principal2 = output.GetDoubles("PV2", 1);
    double[] normals = new double[3 * vertexCount];
    var neighbors = Enumerable.Range(0, vertexCount)
        .Select(static _ => new System.Collections.Generic.HashSet<int>()).ToArray();

    for (int face = 0; face < faces.Length / 3; face++) {
      int a = faces[3 * face];
      int b = faces[3 * face + 1];
      int c = faces[3 * face + 2];
      int aOffset = 3 * a;
      int bOffset = 3 * b;
      int cOffset = 3 * c;
      double ux = vertices[bOffset] - vertices[aOffset];
      double uy = vertices[bOffset + 1] - vertices[aOffset + 1];
      double uz = vertices[bOffset + 2] - vertices[aOffset + 2];
      double vx = vertices[cOffset] - vertices[aOffset];
      double vy = vertices[cOffset + 1] - vertices[aOffset + 1];
      double vz = vertices[cOffset + 2] - vertices[aOffset + 2];
      double nx = uy * vz - uz * vy;
      double ny = uz * vx - ux * vz;
      double nz = ux * vy - uy * vx;
      double areaLength = Math.Sqrt(nx * nx + ny * ny + nz * nz);
      if (!double.IsFinite(areaLength) || areaLength == 0.0) {
        continue;
      }
      foreach (int vertex in new[] { a, b, c }) {
        int offset = 3 * vertex;
        normals[offset] += nx;
        normals[offset + 1] += ny;
        normals[offset + 2] += nz;
      }
      neighbors[a].Add(b);
      neighbors[a].Add(c);
      neighbors[b].Add(a);
      neighbors[b].Add(c);
      neighbors[c].Add(a);
      neighbors[c].Add(b);
    }

    for (int vertex = 0; vertex < vertexCount; vertex++) {
      int offset = 3 * vertex;
      double length = Math.Sqrt(normals[offset] * normals[offset] +
                                normals[offset + 1] * normals[offset + 1] +
                                normals[offset + 2] * normals[offset + 2]);
      if (length > 0.0 && double.IsFinite(length)) {
        normals[offset] /= length;
        normals[offset + 1] /= length;
        normals[offset + 2] /= length;
      }
    }

    int effectiveRadius = Math.Max(radius, 2);
    int[] seen = new int[vertexCount];
    var pending = new System.Collections.Generic.List<int>(vertexCount);
    int count = 0;
    for (int source = 0; source < vertexCount; source++) {
      if (!double.IsFinite(principal1[source]) || !double.IsFinite(principal2[source])) {
        continue;
      }
      pending.Clear();
      pending.Add(source);
      seen[source] = source + 1;
      int layerBegin = 0;
      int layerEnd = 1;
      bool found = false;
      for (int depth = 0; depth < effectiveRadius && !found; depth++) {
        for (int row = layerBegin; row < layerEnd && !found; row++) {
          int vertex = pending[row];
          foreach (int neighbor in neighbors[vertex]) {
            if (seen[neighbor] == source + 1) {
              continue;
            }
            seen[neighbor] = source + 1;
            int first = 3 * source;
            int second = 3 * neighbor;
            double dot = normals[first] * normals[second] +
                         normals[first + 1] * normals[second + 1] +
                         normals[first + 2] * normals[second + 2];
            if (double.IsFinite(dot) && dot < minimumDot) {
              found = true;
              break;
            }
            pending.Add(neighbor);
          }
        }
        layerBegin = layerEnd;
        layerEnd = pending.Count;
      }
      count += found ? 1 : 0;
    }
    return count;
  }

  private static string LargeTurnWarning(int count) {
    string noun = count == 1 ? "vertex" : "vertices";
    string verb = count == 1 ? "has" : "have";
    string pronoun = count == 1 ? "its" : "their";
    return $"principal_curvature: {count} {noun} {verb} a neighbor within the radius whose normal " +
           $"is more than 89 degrees from the vertex normal; {pronoun} PD1, PD2, PV1, and PV2 values " +
           "are not reliable and can change when the mesh rotates. A smaller radius or a finer mesh " +
           "reduces their number.";
  }
}
