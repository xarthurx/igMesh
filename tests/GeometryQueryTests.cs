#nullable enable

using System;
using System.Linq;
using Gsp;
using Xunit;

namespace IgMesh.Tests;

public class GeometryQueryTests {
  // Libigl stores UT_SolidAngle<float,float> in its fast winding BVH.
  private const double FastWindingRtol = 1e-6;
  private const double FastWindingAtol = 1e-7;

  [Fact]
  public void FastWindingNumberMatchesTheOrientedOctahedronAndCacheInputs() {
    double[] points = { 0, 0, 0, 1.5, 0, 0 };
    Bundle outward = Octahedron(points, 1.0, reverse: false);
    Bundle output = GspCase.Call("igmesh.fast_winding_number", "octahedron", outward,
        rtol: FastWindingRtol, atol: FastWindingAtol);
    double[] winding = output.GetDoubles("winding_number", 1);
    Assert.Equal(2, winding.Length);
    Assert.Equal(1.0, winding[0], 2);
    Assert.Equal(0.0, winding[1], 2);
    Assert.Empty(output.Warnings);

    Bundle reversed = Octahedron(new[] { 0.0, 0.0, 0.0 }, 1.0, reverse: true);
    Bundle reversedOutput = GspCase.Call(
        "igmesh.fast_winding_number", "reversed_faces", reversed,
        rtol: FastWindingRtol, atol: FastWindingAtol);
    Assert.Equal(-1.0, reversedOutput.GetDoubles("winding_number", 1)[0], 2);

    Bundle scaled = Octahedron(new[] { 1.5, 0.0, 0.0 }, 2.0, reverse: false);
    Bundle scaledOutput = GspCase.Call(
        "igmesh.fast_winding_number", "scaled_vertices", scaled,
        rtol: FastWindingRtol, atol: FastWindingAtol);
    Assert.Equal(1.0, scaledOutput.GetDoubles("winding_number", 1)[0], 2);
  }

  [Fact]
  public void SignedDistanceMatchesTheOctahedronFaceAndKeepsUnsignedResultsOnOpenMeshes() {
    Bundle input = Octahedron(new[] { 0.0, 0.0, 0.0 }, 1.0, reverse: false)
        .Add("sign_type", 0);
    Bundle output = GspCase.Call("igmesh.signed_distance", "pseudonormal_inside", input);
    double[] distance = output.GetDoubles("distance", 1);
    int[] face = output.GetInts("face", 1);
    double[] closest = output.GetDoubles("closest_point", 3);
    Assert.Equal(-1.0 / Math.Sqrt(3.0), distance[0], 12);
    Assert.InRange(face[0], 0, 7);
    Assert.Equal(1.0 / 3.0, Math.Abs(closest[0]), 12);
    Assert.Equal(1.0 / 3.0, Math.Abs(closest[1]), 12);
    Assert.Equal(1.0 / 3.0, Math.Abs(closest[2]), 12);
    Assert.Empty(output.Warnings);

    Bundle unsigned = Octahedron(new[] { 0.0, 0.0, 0.0 }, 1.0, reverse: false)
        .Add("sign_type", 3);
    Bundle unsignedOutput = GspCase.Call("igmesh.signed_distance", "unsigned_inside", unsigned);
    Assert.Equal(1.0 / Math.Sqrt(3.0), unsignedOutput.GetDoubles("distance", 1)[0], 12);

    Bundle fastSigned = Octahedron(new[] { 0.0, 0.0, 0.0 }, 1.0, reverse: false)
        .Add("sign_type", 4);
    // The single-precision fast winding number gives only the sign, so the distance is exact.
    Bundle fastSignedOutput = GspCase.Call(
        "igmesh.signed_distance", "fast_winding_inside", fastSigned);
    Assert.Equal(-1.0 / Math.Sqrt(3.0), fastSignedOutput.GetDoubles("distance", 1)[0], 12);

    Bundle defaultSign = Octahedron(new[] { 0.0, 0.0, 0.0 }, 1.0, reverse: false);
    Bundle defaultSignOutput = GspCase.Call(
        "igmesh.signed_distance", "default_sign_type", defaultSign);
    Assert.Equal(-1.0 / Math.Sqrt(3.0), defaultSignOutput.GetDoubles("distance", 1)[0], 12);

    Bundle open = MeshFixtures.Mesh(
        new[] { 0.0, 0.0, 0.0, 1.0, 0.0, 0.0, 0.0, 1.0, 0.0 }, 3,
        new[] { 0, 1, 2 }, 1, 3)
        .Add("P", new[] { 0.25, 0.25, 1.0 }, 1, 3)
        .Add("sign_type", 0);
    Bundle openOutput = GspCase.Call("igmesh.signed_distance", "open_pseudonormal", open);
    Assert.True(double.IsNaN(openOutput.GetDoubles("distance", 1)[0]));
    Assert.Equal(new[] { 0.25, 0.25, 0.0 }, openOutput.GetDoubles("closest_point", 3));
    Assert.Equal(0, openOutput.GetInts("face", 1)[0]);
    Assert.Equal(new[] {
      "signed_distance: 1 signed distance values are undefined because pseudonormal sign requires a closed, consistently oriented manifold."
    }, openOutput.Warnings);

    Bundle verySmallMesh = MeshFixtures.Mesh(
        new[] { 0.0, 0.0, 0.0, 1e-300, 0.0, 0.0, 0.0, 1e-300, 0.0 }, 3,
        new[] { 0, 1, 2 }, 1, 3)
        .Add("P", new[] { 1e15, 0.0, 1e15 }, 1, 3)
        .Add("sign_type", 3);
    // This case spans the floating-point range, so it checks the source-coordinate fallback.
    Bundle fallbackOutput = GspCase.Call(
        "igmesh.signed_distance", "tiny_mesh_far_query", verySmallMesh, stable: false);
    Assert.True(double.IsFinite(fallbackOutput.GetDoubles("distance", 1)[0]));
    Assert.InRange(fallbackOutput.GetInts("face", 1)[0], 0, 0);
    Assert.All(fallbackOutput.GetDoubles("closest_point", 3), value => Assert.True(double.IsFinite(value)));
    Assert.Empty(fallbackOutput.Warnings);

    Bundle noFaceInput = MeshFixtures.Mesh(
        new[] { 0.0, 0.0, 0.0, 1.0, 0.0, 0.0, 0.0, 1.0, 0.0 }, 3,
        new[] { 0, 1, 2 }, 1, 3)
        .Add("P", new[] { 1e308, 0.0, 1e308 }, 1, 3)
        .Add("sign_type", 3);
    // This finite query is outside the range of a finite squared distance.
    Bundle noFaceOutput = GspCase.Call(
        "igmesh.signed_distance", "no_nearest_face", noFaceInput, stable: false);
    Assert.True(double.IsNaN(noFaceOutput.GetDoubles("distance", 1)[0]));
    Assert.Equal(-1, noFaceOutput.GetInts("face", 1)[0]);
    Assert.All(noFaceOutput.GetDoubles("closest_point", 3), value => Assert.True(double.IsNaN(value)));
    Assert.Equal(new[] {
      "signed_distance: 1 distance values are undefined because the nearest-point result was non-finite.",
      "signed_distance: 1 face index is undefined because the nearest-point search returned no face.",
      "signed_distance: 1 closest points are undefined because the nearest-point result was non-finite."
    }, noFaceOutput.Warnings);

    Bundle tinyWinding = MeshFixtures.Mesh(
        new[] { 0.0, 0.0, 0.0, 1e-300, 0.0, 0.0, 0.0, 1e-300, 0.0 }, 3,
        new[] { 0, 1, 2 }, 1, 3)
        .Add("P", new[] { 1e15, 0.0, 1e15 }, 1, 3);
    // This case spans the floating-point range, so it checks the far-query winding result.
    Bundle tinyWindingOutput = GspCase.Call(
        "igmesh.fast_winding_number", "tiny_mesh_far_query", tinyWinding,
        rtol: FastWindingRtol, atol: FastWindingAtol, stable: false);
    Assert.Equal(0.0, tinyWindingOutput.GetDoubles("winding_number", 1)[0], 12);
    Assert.Empty(tinyWindingOutput.Warnings);

    Bundle full = Octahedron(new[] { 0.0, 0.0, -1.0 }, 1.0, reverse: false)
        .Add("sign_type", 3);
    // The query is on a shared vertex, so several faces have the same zero distance.
    Bundle fullOutput = GspCase.Call(
        "igmesh.signed_distance", "full_faces", full, stable: false);
    Assert.Equal(0.0, fullOutput.GetDoubles("distance", 1)[0], 12);

    Bundle oneFace = Octahedron(new[] { 0.0, 0.0, -1.0 }, 1.0, reverse: false);
    int[] faces = oneFace.GetInts("F", 3).Take(3).ToArray();
    double[] vertices = oneFace.GetDoubles("V", 3);
    Bundle changedFaces = MeshFixtures.Mesh(vertices, 6, faces, 1, 3)
        .Add("P", new[] { 0.0, 0.0, -1.0 }, 1, 3)
        .Add("sign_type", 3);
    Bundle changedFacesOutput = GspCase.Call(
        "igmesh.signed_distance", "one_face", changedFaces);
    Assert.True(changedFacesOutput.GetDoubles("distance", 1)[0] > 1.0);

    Bundle scaled = Octahedron(new[] { 0.0, 0.0, 0.0 }, 2.0, reverse: false)
        .Add("sign_type", 3);
    Bundle scaledOutput = GspCase.Call("igmesh.signed_distance", "scaled_mesh", scaled);
    Assert.Equal(2.0 / Math.Sqrt(3.0), scaledOutput.GetDoubles("distance", 1)[0], 12);
  }

  // libigl multiplies the distance by 1 - 2w for the winding-number sign types. v2 uses the
  // winding number w only for the sign, so the magnitude is the unsigned distance.
  [Theory]
  [InlineData(2, "winding_sign_open_triangle")]
  [InlineData(4, "fast_winding_sign_open_triangle")]
  public void WindingNumberSignKeepsTheDistanceOfAnOpenMesh(int signType, string caseName) {
    // One triangle. A point 1 above it and a point 1 below it: |w| < 0.5 for both.
    Bundle input = MeshFixtures.Mesh(
        new[] { 0.0, 0.0, 0.0, 1.0, 0.0, 0.0, 0.0, 1.0, 0.0 }, 3,
        new[] { 0, 1, 2 }, 1, 3)
        .Add("P", new[] { 0.25, 0.25, 1.0, 0.25, 0.25, -1.0 }, 2, 3)
        .Add("sign_type", signType);
    Bundle output = GspCase.Call("igmesh.signed_distance", caseName, input);
    Assert.Equal(new[] { 1.0, 1.0 }, output.GetDoubles("distance", 1));
    Assert.Empty(output.Warnings);
  }

  [Theory]
  [InlineData(2, "winding_sign_reversed_faces")]
  [InlineData(4, "fast_winding_sign_reversed_faces")]
  public void WindingNumberSignKeepsTheDistanceInsideReversedFaces(int signType, string caseName) {
    // w is -1 at the center of an octahedron with reversed faces. libigl gives 3 / sqrt(3)
    // for type 2 (1 - 2w = 3).
    Bundle input = Octahedron(new[] { 0.0, 0.0, 0.0 }, 1.0, reverse: true)
        .Add("sign_type", signType);
    Bundle output = GspCase.Call("igmesh.signed_distance", caseName, input);
    Assert.Equal(-1.0 / Math.Sqrt(3.0), output.GetDoubles("distance", 1)[0], 12);
    Assert.Empty(output.Warnings);
  }

  [Fact]
  public void HarmonicMapKeepsTheDiskBoundaryOnTheCircle() {
    Bundle disk = MeshFixtures.TriangleGrid(2).Add("k", 1);
    Bundle output = GspCase.Call("igmesh.harmonic_parametrization", "disk", disk);
    double[] uv = output.GetDoubles("UV", 3);
    Assert.Equal(9, uv.Length / 3);
    Assert.Equal(0.0, uv[3 * 4], 10);
    Assert.Equal(0.0, uv[3 * 4 + 1], 10);
    for (int vertex = 0; vertex < 9; vertex++) {
      if (vertex == 4) {
        continue;
      }
      Assert.Equal(1.0, Math.Sqrt(uv[3 * vertex] * uv[3 * vertex] +
                                 uv[3 * vertex + 1] * uv[3 * vertex + 1]), 10);
      Assert.Equal(0.0, uv[3 * vertex + 2]);
    }
    Assert.Empty(output.Warnings);

    Bundle defaultOrder = MeshFixtures.TriangleGrid(2);
    Bundle defaultOrderOutput = GspCase.Call(
        "igmesh.harmonic_parametrization", "default_order", defaultOrder);
    Assert.Equal(0.0, defaultOrderOutput.GetDoubles("UV", 3)[3 * 4], 10);
    Assert.Empty(defaultOrderOutput.Warnings);

    Bundle orderTwo = MeshFixtures.TriangleGrid(2).Add("k", 2);
    Bundle orderTwoOutput = GspCase.Call(
        "igmesh.harmonic_parametrization", "order_two", orderTwo);
    Assert.Equal(0.0, orderTwoOutput.GetDoubles("UV", 3)[3 * 4], 8);
    Assert.Empty(orderTwoOutput.Warnings);

    Bundle alternate = MeshFixtures.TriangleGrid(2, alternate: true).Add("k", 1);
    Bundle alternateOutput = GspCase.Call(
        "igmesh.harmonic_parametrization", "alternate_faces", alternate);
    Assert.Equal(0.0, alternateOutput.GetDoubles("UV", 3)[3 * 4], 10);

    Bundle stretched = StretchGrid(MeshFixtures.TriangleGrid(2)).Add("k", 1);
    Bundle stretchedOutput = GspCase.Call(
        "igmesh.harmonic_parametrization", "stretched_vertices", stretched);
    Assert.False(uv.SequenceEqual(stretchedOutput.GetDoubles("UV", 3)));

    Bundle disconnected = DiskWithSeparateTriangle().Add("k", 1);
    Bundle disconnectedOutput = GspCase.Call(
        "igmesh.harmonic_parametrization", "disconnected_component", disconnected);
    double[] disconnectedUv = disconnectedOutput.GetDoubles("UV", 3);
    Assert.All(disconnectedUv.Skip(27), value => Assert.True(double.IsNaN(value)));
    Assert.Equal(new[] {
      "harmonic_parametrization: 3 UV rows are undefined for vertices outside the longest boundary loop's component.",
      "harmonic_parametrization: 1 other boundary loops were not mapped to the circle."
    }, disconnectedOutput.Warnings);

    GspCase.CallExpectError(
        "igmesh.harmonic_parametrization", "closed_mesh_no_boundary",
        MeshFixtures.Octahedron().Add("k", 1), "mesh has no valid boundary loop");
  }

  [Fact]
  public void ConstrainedScalarReproducesALinearFieldAndHandlesConflicts() {
    Bundle grid = MeshFixtures.TriangleGrid(2);
    Bundle linearInput = AddLinearBoundaryConstraints(grid);
    Bundle output = GspCase.Call("igmesh.constrained_scalar", "linear_grid", linearInput);
    Assert.Equal(3.0, output.GetDoubles("S", 1)[4], 10);
    Assert.Empty(output.Warnings);

    Bundle offsetInput = AddLinearBoundaryConstraints(MeshFixtures.TriangleGrid(2), 5.0);
    Bundle offsetOutput = GspCase.Call(
        "igmesh.constrained_scalar", "offset_values", offsetInput);
    Assert.Equal(8.0, offsetOutput.GetDoubles("S", 1)[4], 10);

    Bundle alternateInput = AddLinearBoundaryConstraints(
        MeshFixtures.TriangleGrid(2, alternate: true));
    Bundle alternateOutput = GspCase.Call(
        "igmesh.constrained_scalar", "alternate_faces", alternateInput);
    Assert.Equal(3.0, alternateOutput.GetDoubles("S", 1)[4], 10);

    Bundle stretchedInput = AddLinearBoundaryConstraints(StretchGrid(MeshFixtures.TriangleGrid(2)));
    Bundle stretchedOutput = GspCase.Call(
        "igmesh.constrained_scalar", "stretched_vertices", stretchedInput);
    Assert.Equal(4.0, stretchedOutput.GetDoubles("S", 1)[4], 10);

    Bundle conflict = MeshFixtures.Mesh(
        new[] { 0.0, 0.0, 0.0, 1.0, 0.0, 0.0, 0.0, 1.0, 0.0 }, 3,
        new[] { 0, 1, 2 }, 1, 3)
        .Add("indices", new[] { 0, 0, 1, 2, 1 }, 5, 1)
        .Add("values", new[] { 1.0, 2.0, 2.0, 3.0, 2.0 }, 5, 1);
    Bundle conflictOutput = GspCase.Call(
        "igmesh.constrained_scalar", "conflicting_duplicates", conflict);
    double[] conflictValues = conflictOutput.GetDoubles("S", 1);
    Assert.True(double.IsNaN(conflictValues[0]));
    Assert.Equal(2.0, conflictValues[1]);
    Assert.Equal(3.0, conflictValues[2]);
    Assert.Equal(new[] {
      "constrained_scalar: 1 scalar values are undefined because a vertex has conflicting duplicate constraints."
    }, conflictOutput.Warnings);

    Bundle disconnected = DiskWithSeparateTriangle();
    double[] vertices = disconnected.GetDoubles("V", 3);
    int[] gridIndices = Enumerable.Range(0, 9).ToArray();
    double[] gridValues = gridIndices.Select(index =>
        vertices[3 * index] + 2.0 * vertices[3 * index + 1]).ToArray();
    Bundle partialInput = disconnected.Add("indices", gridIndices, 9, 1)
        .Add("values", gridValues, 9, 1);
    Bundle partialOutput = GspCase.Call(
        "igmesh.constrained_scalar", "unanchored_component", partialInput);
    double[] partialValues = partialOutput.GetDoubles("S", 1);
    Assert.All(partialValues.Skip(9), value => Assert.True(double.IsNaN(value)));
    Assert.Equal(new[] {
      "constrained_scalar: 3 scalar values are undefined because their connected component has no valid constraint."
    }, partialOutput.Warnings);
  }

  [Fact]
  public void IsolinesReturnStraightAndClosedPolylinesWithCheckedRelations() {
    Bundle grid = MeshFixtures.TriangleGrid(2);
    double[] scalar = Enumerable.Range(0, 9).Select(index => (double)(index % 3)).ToArray();
    Bundle input = grid.Add("S", scalar, 9, 1)
        .Add("iso_values", new[] { 0.5 }, 1, 1);
    Bundle output = GspCase.Call("igmesh.isolines", "linear_field", input);
    double[] points = output.GetDoubles("P", 3);
    int[] line = output.GetInts("polyline", 1);
    int[] isoIndex = output.GetInts("iso_index", 1);
    int[] lineIso = output.GetInts("polyline_iso", 1);
    Assert.True(points.Length >= 6);
    Assert.All(line, value => Assert.Equal(0, value));
    Assert.All(isoIndex, value => Assert.Equal(0, value));
    Assert.Equal(new[] { 0 }, lineIso);
    double[] x = Enumerable.Range(0, points.Length / 3).Select(i => points[3 * i]).ToArray();
    double[] y = Enumerable.Range(0, points.Length / 3).Select(i => points[3 * i + 1]).ToArray();
    Assert.All(x, value => Assert.Equal(0.5, value, 12));
    Assert.Equal(0.0, y.Min(), 12);
    Assert.Equal(2.0, y.Max(), 12);
    Assert.Empty(output.Warnings);

    Bundle closed = ClosedContourGrid().Add("S", CircleScalar(), 25, 1)
        .Add("iso_values", new[] { 2.5 }, 1, 1);
    Bundle closedOutput = GspCase.Call("igmesh.isolines", "closed_contour", closed);
    double[] closedPoints = closedOutput.GetDoubles("P", 3);
    int[] closedLines = closedOutput.GetInts("polyline", 1);
    Assert.Single(closedOutput.GetInts("polyline_iso", 1));
    Assert.Equal(closedPoints.Take(3), closedPoints.TakeLast(3));
    Assert.All(closedLines, value => Assert.Equal(0, value));
    Assert.Empty(closedOutput.Warnings);

    Bundle constantTriangles = MeshFixtures.Mesh(
        new[] { 0.0, 0.0, 0.0, 1.0, 0.0, 0.0, 0.0, 1.0, 0.0,
                2.0, 0.0, 0.0, 3.0, 0.0, 0.0, 2.0, 1.0, 0.0 }, 6,
        new[] { 0, 1, 2, 3, 4, 5 }, 2, 3)
        .Add("S", new[] { 4.0, 4.0, 4.0, 7.0, 7.0, 7.0 }, 6, 1)
        .Add("iso_values", new[] { 4.0, 7.0 }, 2, 1);
    // Exact level equality leaves the line result undefined for each triangle.
    Bundle constantOutput = GspCase.Call(
        "igmesh.isolines", "constant_triangles_at_levels", constantTriangles, stable: false);
    Assert.Empty(constantOutput.GetDoubles("P", 3));
    Assert.Empty(constantOutput.GetInts("polyline", 1));
    Assert.Empty(constantOutput.GetInts("iso_index", 1));
    Assert.Empty(constantOutput.GetInts("polyline_iso", 1));
    Assert.Equal(new[] {
      "isolines: 1 triangle has all three scalar values equal to iso_values[0]; no line is defined for that triangle.",
      "isolines: 1 triangle has all three scalar values equal to iso_values[1]; no line is defined for that triangle."
    }, constantOutput.Warnings);
  }

  [Fact]
  public void FastWindingNumberMatchesRhinoTrianglePackingForMixedStorage() {
    (Bundle packed, Bundle explicitTriangles) = MixedStorageTrianglePair();
    double[] points = { 0.25, 0.25, 0.2, 1.5, 0.5, 0.2 };
    Bundle input = packed.Add("P", points, 2, 3);
    Bundle explicitInput = explicitTriangles.Add("P", points, 2, 3);

    Bundle output = GspCase.Call(
        "igmesh.fast_winding_number", "mixed_storage", input,
        rtol: FastWindingRtol, atol: FastWindingAtol);
    Bundle explicitOutput = Native.Call("igmesh.fast_winding_number", explicitInput);

    Assert.Equal(explicitOutput.GetDoubles("winding_number", 1),
                 output.GetDoubles("winding_number", 1));
    Assert.All(output.GetDoubles("winding_number", 1), value => Assert.True(double.IsFinite(value)));
    Assert.Empty(output.Warnings);
  }

  [Fact]
  public void SignedDistanceMatchesRhinoTrianglePackingForMixedStorage() {
    (Bundle packed, Bundle explicitTriangles) = MixedStorageTrianglePair();
    double[] points = { 0.25, 0.25, 0.5, 1.5, 0.5, 0.5 };
    Bundle input = packed.Add("P", points, 2, 3).Add("sign_type", 3);
    Bundle explicitInput = explicitTriangles.Add("P", points, 2, 3).Add("sign_type", 3);

    Bundle output = GspCase.Call("igmesh.signed_distance", "mixed_storage", input);
    Bundle explicitOutput = Native.Call("igmesh.signed_distance", explicitInput);

    Assert.Equal(new[] { 0.5, 0.5 }, output.GetDoubles("distance", 1));
    Assert.Equal(explicitOutput.GetDoubles("distance", 1), output.GetDoubles("distance", 1));
    Assert.Equal(explicitOutput.GetInts("face", 1), output.GetInts("face", 1));
    Assert.Equal(explicitOutput.GetDoubles("closest_point", 3),
                 output.GetDoubles("closest_point", 3));
    Assert.Empty(output.Warnings);
  }

  [Fact]
  public void HarmonicMapMatchesRhinoTrianglePackingForMixedStorage() {
    (Bundle packed, Bundle explicitTriangles) = MixedStorageTrianglePair();
    Bundle input = packed.Add("k", 1);
    Bundle explicitInput = explicitTriangles.Add("k", 1);

    Bundle output = GspCase.Call(
        "igmesh.harmonic_parametrization", "mixed_storage", input);
    Bundle explicitOutput = Native.Call("igmesh.harmonic_parametrization", explicitInput);
    double[] uv = output.GetDoubles("UV", 3);

    Assert.Equal(explicitOutput.GetDoubles("UV", 3), uv);
    Assert.Equal(5, uv.Length / 3);
    Assert.All(uv, value => Assert.True(double.IsFinite(value)));
    Assert.Equal(new[] { 0.0, 0.0, 0.0, 0.0, 0.0 },
                 Enumerable.Range(0, 5).Select(vertex => uv[3 * vertex + 2]));
    Assert.Empty(output.Warnings);
  }

  [Fact]
  public void ConstrainedScalarMatchesRhinoTrianglePackingForMixedStorage() {
    (Bundle packed, Bundle explicitTriangles) = MixedStorageTrianglePair();
    int[] indices = { 0, 1, 2, 3 };
    double[] values = { 0, 1, 3, 2 };
    Bundle input = packed.Add("indices", indices, 4, 1).Add("values", values, 4, 1);
    Bundle explicitInput = explicitTriangles.Add("indices", indices, 4, 1)
        .Add("values", values, 4, 1);

    Bundle output = GspCase.Call("igmesh.constrained_scalar", "mixed_storage", input);
    Bundle explicitOutput = Native.Call("igmesh.constrained_scalar", explicitInput);

    Assert.Equal(explicitOutput.GetDoubles("S", 1), output.GetDoubles("S", 1));
    Assert.Equal(2.0, output.GetDoubles("S", 1)[4], 12);
    Assert.Empty(output.Warnings);
  }

  [Fact]
  public void IsolinesMatchRhinoTrianglePackingForMixedStorage() {
    (Bundle packed, Bundle explicitTriangles) = MixedStorageTrianglePair();
    double[] scalar = { 0, 1, 1, 0, 2 };
    double[] isoValues = { 0.5 };
    Bundle input = packed.Add("S", scalar, 5, 1).Add("iso_values", isoValues, 1, 1);
    Bundle explicitInput = explicitTriangles.Add("S", scalar, 5, 1)
        .Add("iso_values", isoValues, 1, 1);

    Bundle output = GspCase.Call("igmesh.isolines", "mixed_storage", input);
    Bundle explicitOutput = Native.Call("igmesh.isolines", explicitInput);
    double[] points = output.GetDoubles("P", 3);

    Assert.Equal(explicitOutput.GetDoubles("P", 3), points);
    Assert.Equal(explicitOutput.GetInts("polyline", 1), output.GetInts("polyline", 1));
    Assert.Equal(explicitOutput.GetInts("iso_index", 1), output.GetInts("iso_index", 1));
    Assert.Equal(explicitOutput.GetInts("polyline_iso", 1), output.GetInts("polyline_iso", 1));
    Assert.True(points.Length >= 6);
    Assert.All(Enumerable.Range(0, points.Length / 3),
        index => Assert.Equal(0.5, points[3 * index], 12));
    Assert.Equal(0.0, points.Skip(1).Where((_, index) => index % 3 == 0).Min(), 12);
    Assert.Equal(1.0, points.Skip(1).Where((_, index) => index % 3 == 0).Max(), 12);
    Assert.Empty(output.Warnings);
  }

  private static Bundle Octahedron(double[] points, double scale, bool reverse) {
    Bundle source = MeshFixtures.Octahedron();
    double[] vertices = source.GetDoubles("V", 3);
    for (int i = 0; i < vertices.Length; i++) {
      vertices[i] *= scale;
    }
    int[] faces = source.GetInts("F", 3);
    if (reverse) {
      for (int face = 0; face < faces.Length / 3; face++) {
        (faces[3 * face + 1], faces[3 * face + 2]) =
            (faces[3 * face + 2], faces[3 * face + 1]);
      }
    }
    return MeshFixtures.Mesh(vertices, 6, faces, faces.Length / 3, 3)
        .Add("P", points, points.Length / 3, 3);
  }

  private static (Bundle Packed, Bundle Explicit) MixedStorageTrianglePair() {
    double[] vertices = {
      0, 0, 0,
      1, 0, 0,
      1, 1, 0,
      0, 1, 0,
      2, 0.5, 0
    };
    int[] mixedFaces = {
      0, 1, 2, 3,
      1, 4, 2, 2
    };
    Bundle mixed = MeshFixtures.Mesh(vertices, 5, mixedFaces, 2, 4);
    int[] packedFaces = MeshFacePacking.PackQuadRows(
        mixed.GetInts("F", 4), MeshFaces.Triangles, out int packedColumns);
    Assert.Equal(3, packedColumns);
    Bundle packed = MeshFixtures.Mesh(
        vertices, 5, packedFaces, packedFaces.Length / packedColumns, packedColumns);

    int[] explicitFaces = {
      0, 1, 2,
      0, 2, 3,
      1, 4, 2
    };
    Bundle explicitTriangles = MeshFixtures.Mesh(vertices, 5, explicitFaces, 3, 3);
    Assert.Equal(explicitFaces, packed.GetInts("F", 3));
    return (packed, explicitTriangles);
  }

  private static Bundle StretchGrid(Bundle mesh) {
    double[] vertices = mesh.GetDoubles("V", 3);
    for (int i = 0; i < vertices.Length; i += 3) {
      vertices[i] *= 2.0;
    }
    int[] faces = mesh.GetInts("F", 3);
    return MeshFixtures.Mesh(vertices, vertices.Length / 3, faces, faces.Length / 3, 3);
  }

  private static Bundle AddLinearBoundaryConstraints(Bundle mesh, double offset = 0.0) {
    double[] vertices = mesh.GetDoubles("V", 3);
    int side = (int)Math.Sqrt(vertices.Length / 3);
    var indices = Enumerable.Range(0, side * side)
        .Where(index => index % side == 0 || index % side == side - 1 ||
                        index / side == 0 || index / side == side - 1)
        .ToArray();
    double[] values = indices.Select(index => vertices[3 * index] +
                                               2.0 * vertices[3 * index + 1] + offset).ToArray();
    return mesh.Add("indices", indices, indices.Length, 1)
        .Add("values", values, values.Length, 1);
  }

  private static Bundle DiskWithSeparateTriangle() {
    Bundle disk = MeshFixtures.TriangleGrid(2);
    double[] vertices = disk.GetDoubles("V", 3).Concat(new[] { 4.0, 0.0, 0.0, 5.0, 0.0, 0.0, 4.0, 1.0, 0.0 }).ToArray();
    int[] faces = disk.GetInts("F", 3).Concat(new[] { 9, 10, 11 }).ToArray();
    return MeshFixtures.Mesh(vertices, 12, faces, faces.Length / 3, 3);
  }

  private static Bundle ClosedContourGrid() {
    Bundle grid = MeshFixtures.TriangleGrid(4);
    double[] vertices = grid.GetDoubles("V", 3);
    for (int i = 0; i < vertices.Length; i += 3) {
      vertices[i] -= 2.0;
      vertices[i + 1] -= 2.0;
    }
    int[] faces = grid.GetInts("F", 3);
    return MeshFixtures.Mesh(vertices, 25, faces, faces.Length / 3, 3);
  }

  private static double[] CircleScalar() {
    double[] values = new double[25];
    for (int vertex = 0; vertex < values.Length; vertex++) {
      int x = vertex % 5 - 2;
      int y = vertex / 5 - 2;
      values[vertex] = x * x + y * y;
    }
    return values;
  }
}
