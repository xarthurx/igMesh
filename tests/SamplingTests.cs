#nullable enable

using System;
using System.Linq;
using Gsp;
using Xunit;

namespace IgMesh.Tests;

public class SamplingTests {
  [Fact]
  public void RandomPointsLieOnTheirFacesAndRepeatForTheSameSeed() {
    Bundle input = MeshFixtures.TriangleGrid().Add("count", 40).Add("seed", 42L);
    Bundle output = GspCase.Call("igmesh.random_points", "grid_seed_42", input);
    Bundle repeated = GspCase.Call("igmesh.random_points", "grid_seed_42", input);
    AssertSamplesOnFaces(input, output);
    Assert.Empty(output.Warnings);
    Assert.Equal(output.GetDoubles("P", 3), repeated.GetDoubles("P", 3));
    Assert.Equal(output.GetInts("face", 1), repeated.GetInts("face", 1));
  }

  [Fact]
  public void RandomPointsChangeForADifferentSeed() {
    Bundle first = GspCase.Call(
        "igmesh.random_points", "grid_seed_42", MeshFixtures.TriangleGrid().Add("count", 40).Add("seed", 42L));
    Bundle second = GspCase.Call(
        "igmesh.random_points", "grid_seed_43", MeshFixtures.TriangleGrid().Add("count", 40).Add("seed", 43L));
    Assert.False(first.GetDoubles("P", 3).SequenceEqual(second.GetDoubles("P", 3)));
  }

  [Fact]
  public void RandomPointsReturnEmptyArraysForZeroCountAndEmptyMesh() {
    Bundle input = MeshFixtures.Mesh(Array.Empty<double>(), 0, Array.Empty<int>(), 0, 3)
        .Add("count", 0).Add("seed", 42L);
    Bundle output = GspCase.Call("igmesh.random_points", "empty_mesh_zero_count", input);
    Assert.Empty(output.GetDoubles("P", 3));
    Assert.Empty(output.GetInts("face", 1));
  }

  [Fact]
  public void RandomPointsSkipZeroAreaFaces() {
    Bundle input = MeshFixtures.Mesh(
        new double[] { 0, 0, 0, 1, 0, 0, 2, 0, 0, 0, 1, 0 }, 4,
        new[] { 0, 1, 2, 0, 1, 3 }, 2, 3).Add("count", 32).Add("seed", 9L);
    Bundle output = GspCase.Call("igmesh.random_points", "skip_zero_area_face", input);
    Assert.All(output.GetInts("face", 1), face => Assert.Equal(1, face));
    Assert.Equal(new[] {
      "random_points: skipped 1 zero-area face; valid faces remain."
    }, output.Warnings);
    AssertSamplesOnFaces(input, output);
  }

  [Fact]
  public void RandomPointsKeepALargeFiniteAreaFaceBesideAUnitFace() {
    Bundle input = MeshFixtures.Mesh(
        new double[] { 0, 0, 0, 1e200, 0, 0, 0, 1e200, 0,
                       10, 0, 0, 11, 0, 0, 10, 1, 0 }, 6,
        new[] { 0, 1, 2, 3, 4, 5 }, 2, 3).Add("count", 8).Add("seed", 19L);
    Bundle output = GspCase.Call(
        "igmesh.random_points", "large_finite_area_face", input);
    Assert.NotEmpty(output.GetDoubles("P", 3));
    Assert.All(output.GetInts("face", 1), face => Assert.Equal(0, face));
    Assert.Empty(output.Warnings);
    double[] points = output.GetDoubles("P", 3);
    for (int i = 0; i < points.Length; i += 3) {
      Assert.InRange(points[i], 0, 1e200);
      Assert.InRange(points[i + 1], 0, 1e200);
      Assert.Equal(0, points[i + 2]);
      Assert.True(points[i] + points[i + 1] <= 1e200 * (1 + 1e-15));
    }
  }

  [Fact]
  public void RandomPointsKeepALargeFiniteAreaTriangleAlone() {
    const double side = 1e200;
    Bundle input = MeshFixtures.Mesh(
        new[] { 0d, 0, 0, side, 0, 0, 0, side, 0 }, 3,
        new[] { 0, 1, 2 }, 1, 3).Add("count", 8).Add("seed", 29L);
    Bundle output = GspCase.Call(
        "igmesh.random_points", "large_finite_area_triangle", input);
    Assert.Equal(8, output.Rows("P"));
    Assert.All(output.GetInts("face", 1), face => Assert.Equal(0, face));
    Assert.Empty(output.Warnings);
    double[] points = output.GetDoubles("P", 3);
    for (int i = 0; i < points.Length; i += 3) {
      Assert.InRange(points[i], 0, side);
      Assert.InRange(points[i + 1], 0, side);
      Assert.Equal(0, points[i + 2]);
      Assert.True(points[i] + points[i + 1] <= side * (1 + 1e-15));
    }
  }

  [Fact]
  public void RandomPointsInterpolateExtremeCoordinatesWithoutOverflow() {
    const double side = 1e154;
    Bundle input = MeshFixtures.Mesh(
        new[] { double.MaxValue, 0, 0, double.MaxValue, side, 0, double.MaxValue, 0, side }, 3,
        new[] { 0, 1, 2 }, 1, 3).Add("count", 64).Add("seed", 1L);
    Bundle output = GspCase.Call(
        "igmesh.random_points", "extreme_finite_coordinates", input);
    double[] points = output.GetDoubles("P", 3);
    for (int row = 0; row < points.Length / 3; row++) {
      Assert.Equal(double.MaxValue, points[3 * row]);
      Assert.InRange(points[3 * row + 1], 0, side);
      Assert.InRange(points[3 * row + 2], 0, side);
      Assert.True(points[3 * row + 1] + points[3 * row + 2] <= side * (1 + 1e-15));
    }
    Assert.Equal(64, output.Rows("P"));
    Assert.All(output.GetInts("face", 1), face => Assert.Equal(0, face));
    Assert.Empty(output.Warnings);
  }

  [Fact]
  public void RandomPointsIgnoreAnUnreferencedVertex() {
    Bundle input = MeshFixtures.Mesh(
        new double[] { 0, 0, 0, 1, 0, 0, 0, 1, 0, 100, 100, 100 }, 4,
        new[] { 0, 1, 2 }, 1, 3).Add("count", 12).Add("seed", 10L);
    Bundle output = GspCase.Call("igmesh.random_points", "unreferenced_vertex", input);
    AssertSamplesOnFaces(input, output);
    Assert.All(output.GetDoubles("P", 3), value => Assert.InRange(value, -1e-12, 1 + 1e-12));
  }

  [Fact]
  public void RandomPointsRejectInt32MaximumCount() {
    Bundle input = MeshFixtures.TriangleGrid().Add("count", int.MaxValue).Add("seed", 42L);
    GspException error = GspCase.CallExpectError(
        "igmesh.random_points", "count_int_max", input, "count");
    Assert.Equal(GspStatus.BadInput, error.Status);
  }

  [Fact]
  public void RandomPointsRejectPositiveCountOnAnEmptyMesh() {
    Bundle input = MeshFixtures.Mesh(Array.Empty<double>(), 0, Array.Empty<int>(), 0, 3)
        .Add("count", 1).Add("seed", 42L);
    GspException error = GspCase.CallExpectError(
        "igmesh.random_points", "empty_mesh_positive_count", input, "mesh has no faces");
    Assert.Equal(GspStatus.FunctionError, error.Status);
  }

  [Fact]
  public void BlueNoisePointsKeepTheMinimumDistanceAndUseLocalSeedState() {
    Bundle input = MeshFixtures.TriangleGrid().Add("count", 32).Add("seed", 42L);
    Bundle output = GspCase.Call(
        "igmesh.blue_noise_points", "grid_seed_42", input,
        loose: new[] { "P", "face" });
    Bundle repeated = GspCase.Call(
        "igmesh.blue_noise_points", "grid_seed_42", input,
        loose: new[] { "P", "face" });
    double[] points = output.GetDoubles("P", 3);
    int[] faces = output.GetInts("face", 1);
    Assert.True(points.Length > 0);
    Assert.Empty(output.Warnings);
    Assert.Equal(points.Length / 3, faces.Length);
    Assert.Equal(points, repeated.GetDoubles("P", 3));
    Assert.Equal(faces, repeated.GetInts("face", 1));
    Assert.All(faces, face => Assert.InRange(face, 0, 17));

    double radius = Math.Sqrt(9.0 / (32 * 0.6162910373 * Math.PI));
    for (int i = 0; i < faces.Length; i++) {
      for (int j = i + 1; j < faces.Length; j++) {
        double dx = points[3 * i] - points[3 * j];
        double dy = points[3 * i + 1] - points[3 * j + 1];
        double dz = points[3 * i + 2] - points[3 * j + 2];
        Assert.True(Math.Sqrt(dx * dx + dy * dy + dz * dz) >= radius - 1e-10);
      }
    }
  }

  [Fact]
  public void BlueNoiseReturnsEmptyArraysForZeroCountAndEmptyMesh() {
    Bundle input = MeshFixtures.Mesh(Array.Empty<double>(), 0, Array.Empty<int>(), 0, 3)
        .Add("count", 0).Add("seed", 42L);
    Bundle output = GspCase.Call(
        "igmesh.blue_noise_points", "empty_mesh_zero_count", input);
    Assert.Empty(output.GetDoubles("P", 3));
    Assert.Empty(output.GetInts("face", 1));
  }

  [Fact]
  public void BlueNoiseRejectsInt32MaximumCount() {
    Bundle input = MeshFixtures.TriangleGrid().Add("count", int.MaxValue).Add("seed", 42L);
    GspException error = GspCase.CallExpectError(
        "igmesh.blue_noise_points", "count_int_max", input, "count");
    Assert.Equal(GspStatus.BadInput, error.Status);
  }

  [Fact]
  public void BlueNoiseRejectsAZeroAreaMesh() {
    Bundle input = MeshFixtures.Mesh(
        new double[] { 0, 0, 0, 1, 0, 0, 2, 0, 0 }, 3,
        new[] { 0, 1, 2 }, 1, 3).Add("count", 1).Add("seed", 42L);
    GspException error = GspCase.CallExpectError(
        "igmesh.blue_noise_points", "zero_area_mesh", input, "no positive finite-area faces");
    Assert.Equal(GspStatus.FunctionError, error.Status);
  }

  [Fact]
  public void BlueNoiseSkipsADegenerateFaceAndMapsSampledFacesBack() {
    Bundle input = MeshFixtures.Mesh(
        new double[] { 0, 0, 0, 1, 0, 0, 2, 0, 0, 0, 1, 0 }, 4,
        new[] { 0, 1, 2, 0, 1, 3 }, 2, 3).Add("count", 8).Add("seed", 10L);
    Bundle output = GspCase.Call(
        "igmesh.blue_noise_points", "degenerate_face", input,
        loose: new[] { "P", "face" });
    Assert.NotEmpty(output.GetDoubles("P", 3));
    Assert.All(output.GetInts("face", 1), face => Assert.Equal(1, face));
    Assert.Equal(new[] {
      "blue_noise_points: skipped 1 zero-area face; valid faces remain."
    }, output.Warnings);
    AssertSamplesOnFaces(input, output);
  }

  [Fact]
  public void BlueNoiseKeepsALargeFiniteAreaFaceBesideAUnitFaceAndMapsItsIndex() {
    Bundle input = MeshFixtures.Mesh(
        new double[] { 0, 0, 0, 1, 0, 0, 0, 1, 0,
                       10, 0, 0, 1e200, 0, 0, 10, 1e200, 0 }, 6,
        new[] { 0, 1, 2, 3, 4, 5 }, 2, 3).Add("count", 8).Add("seed", 19L);
    Bundle output = GspCase.Call(
        "igmesh.blue_noise_points", "large_finite_area_beside_unit", input,
        loose: new[] { "P", "face" });
    Assert.NotEmpty(output.GetDoubles("P", 3));
    Assert.All(output.GetInts("face", 1), face => Assert.Equal(1, face));
    Assert.Equal(new[] {
      "blue_noise_points: skipped 1 face whose area collapsed to zero in libigl arithmetic; valid faces remain."
    }, output.Warnings);
    double[] points = output.GetDoubles("P", 3);
    for (int i = 0; i < points.Length; i += 3) {
      Assert.InRange(points[i], 10, 1e200);
      Assert.InRange(points[i + 1], 0, 1e200);
      Assert.Equal(0, points[i + 2]);
    }
  }

  [Fact]
  public void BlueNoiseKeepsALargeFiniteAreaTriangleAlone() {
    const double side = 1e200;
    Bundle input = MeshFixtures.Mesh(
        new[] { 0d, 0, 0, side, 0, 0, 0, side, 0 }, 3,
        new[] { 0, 1, 2 }, 1, 3).Add("count", 8).Add("seed", 31L);
    Bundle output = GspCase.Call(
        "igmesh.blue_noise_points", "large_finite_area_triangle", input,
        loose: new[] { "P", "face" });
    double[] points = output.GetDoubles("P", 3);
    Assert.NotEmpty(points);
    Assert.All(output.GetInts("face", 1), face => Assert.Equal(0, face));
    Assert.Empty(output.Warnings);
    for (int i = 0; i < points.Length; i += 3) {
      Assert.InRange(points[i], 0, side);
      Assert.InRange(points[i + 1], 0, side);
      Assert.Equal(0, points[i + 2]);
      Assert.True(points[i] + points[i + 1] <= side * (1 + 1e-15));
    }
  }

  [Fact]
  public void BlueNoiseNormalizesFiniteOppositeSignCoordinatesWithoutOverflow() {
    const double extent = 1e308;
    Bundle input = MeshFixtures.Mesh(
        new[] { extent, 0d, 0, -extent, 0, 0, extent, extent, 0 }, 3,
        new[] { 0, 1, 2 }, 1, 3).Add("count", 8).Add("seed", 37L);
    Bundle output = GspCase.Call(
        "igmesh.blue_noise_points", "opposite_sign_overflow", input,
        loose: new[] { "P", "face" });
    double[] points = output.GetDoubles("P", 3);
    Assert.NotEmpty(points);
    Assert.All(output.GetInts("face", 1), face => Assert.Equal(0, face));
    Assert.Empty(output.Warnings);
    for (int i = 0; i < points.Length; i += 3) {
      Assert.True(double.IsFinite(points[i]));
      Assert.True(double.IsFinite(points[i + 1]));
      Assert.InRange(points[i], -extent, extent);
      Assert.InRange(points[i + 1], 0, extent);
      Assert.Equal(0, points[i + 2]);
    }
  }

  [Fact]
  public void BlueNoiseWarnsWhenLibiglAreaArithmeticCollapsesAFace() {
    Bundle input = MeshFixtures.Mesh(
        new double[] { 0, 0, 0, 1e100, 0, 0, 0, 1e100, 0, 1e100, 1e-250, 0 }, 4,
        new[] { 0, 1, 2, 0, 1, 3 }, 2, 3).Add("count", 8).Add("seed", 23L);
    Bundle output = GspCase.Call(
        "igmesh.blue_noise_points", "libigl_area_collapse", input,
        loose: new[] { "P", "face" });
    Assert.NotEmpty(output.GetDoubles("P", 3));
    Assert.All(output.GetInts("face", 1), face => Assert.Equal(0, face));
    Assert.Equal(new[] {
      "blue_noise_points: skipped 1 face whose area collapsed to zero in libigl arithmetic; valid faces remain."
    }, output.Warnings);
    double[] points = output.GetDoubles("P", 3);
    for (int i = 0; i < points.Length; i += 3) {
      Assert.InRange(points[i], 0, 1e100);
      Assert.InRange(points[i + 1], 0, 1e100);
      Assert.Equal(0, points[i + 2]);
    }
  }

  [Fact]
  public void BlueNoiseHandlesTinyAndFarTranslatedMeshes() {
    Bundle tiny = MeshFixtures.Mesh(
        new double[] { 0, 0, 0, 1e-100, 0, 0, 0, 1e-100, 0 }, 3,
        new[] { 0, 1, 2 }, 1, 3).Add("count", 1).Add("seed", 17L);
    Bundle tinyOutput = GspCase.Call(
        "igmesh.blue_noise_points", "tiny_triangle", tiny,
        loose: new[] { "P", "face" });
    double[] tinyPoints = tinyOutput.GetDoubles("P", 3);
    Assert.NotEmpty(tinyPoints);
    Assert.All(tinyPoints, value => Assert.True(double.IsFinite(value)));
    Assert.All(tinyOutput.GetInts("face", 1), face => Assert.Equal(0, face));
    Assert.All(tinyPoints.Where((_, index) => index % 3 < 2),
        value => Assert.InRange(value, 0, 1e-100));

    Bundle translated = MeshFixtures.Mesh(
        new double[] { 0, 0, 1e100, 1, 0, 1e100, 0, 1, 1e100 }, 3,
        new[] { 0, 1, 2 }, 1, 3).Add("count", 1).Add("seed", 17L);
    Bundle translatedOutput = GspCase.Call(
        "igmesh.blue_noise_points", "translated_triangle", translated,
        loose: new[] { "P", "face" });
    AssertSamplesOnFaces(translated, translatedOutput);
    Assert.All(translatedOutput.GetDoubles("P", 3).Where((_, index) => index % 3 == 2),
        value => Assert.Equal(1e100, value));
  }

  private static void AssertSamplesOnFaces(Bundle input, Bundle output) {
    double[] vertices = input.GetDoubles("V", 3);
    int[] faces = input.GetInts("F", 3);
    double[] points = output.GetDoubles("P", 3);
    int[] sampledFaces = output.GetInts("face", 1);
    Assert.Equal(points.Length / 3, sampledFaces.Length);
    for (int sample = 0; sample < sampledFaces.Length; sample++) {
      int face = sampledFaces[sample];
      Assert.InRange(face, 0, faces.Length / 3 - 1);
      int a = faces[3 * face];
      int b = faces[3 * face + 1];
      int c = faces[3 * face + 2];
      double[] ab = MeshFixtures.Subtract(MeshFixtures.Point(vertices, b), MeshFixtures.Point(vertices, a));
      double[] ac = MeshFixtures.Subtract(MeshFixtures.Point(vertices, c), MeshFixtures.Point(vertices, a));
      double[] ap = MeshFixtures.Subtract(
          new[] { points[3 * sample], points[3 * sample + 1], points[3 * sample + 2] },
          MeshFixtures.Point(vertices, a));
      double d00 = MeshFixtures.Dot(ab, ab);
      double d01 = MeshFixtures.Dot(ab, ac);
      double d11 = MeshFixtures.Dot(ac, ac);
      double d20 = MeshFixtures.Dot(ap, ab);
      double d21 = MeshFixtures.Dot(ap, ac);
      double denominator = d00 * d11 - d01 * d01;
      double v = (d11 * d20 - d01 * d21) / denominator;
      double w = (d00 * d21 - d01 * d20) / denominator;
      double u = 1 - v - w;
      Assert.InRange(u, -1e-10, 1 + 1e-10);
      Assert.InRange(v, -1e-10, 1 + 1e-10);
      Assert.InRange(w, -1e-10, 1 + 1e-10);
      double[] normal = MeshFixtures.Cross(ab, ac);
      double height = MeshFixtures.Dot(ap, normal) / MeshFixtures.Norm(normal);
      double edgeScale = Math.Max(1.0, Math.Max(MeshFixtures.Norm(ab), MeshFixtures.Norm(ac)));
      Assert.InRange(Math.Abs(height), 0, edgeScale * 1e-10);
    }
  }
}
