#nullable enable

using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using Gsp;
using Xunit;

namespace IgMesh.Tests;

public sealed class PlanarizeBenchmarkFactAttribute : FactAttribute {
  public PlanarizeBenchmarkFactAttribute(
      [CallerFilePath] string? sourceFilePath = null,
      [CallerLineNumber] int sourceLineNumber = -1)
      : base(sourceFilePath, sourceLineNumber) {
    if (Environment.GetEnvironmentVariable("IGMESH_PLANARIZE_BENCHMARK") != "1") {
      Skip = "Set IGMESH_PLANARIZE_BENCHMARK=1 to run the planarization benchmark.";
    }
  }
}

public class PlanarizeBenchmarkTests {
  private const int MeasuredCalls = 5;
  private const string ResultPath = "/tmp/igmesh-planarize-benchmark.tsv";

  [PlanarizeBenchmarkFact]
  public void MeasuresColdAndWarmCallsOnEachRequestedWarpedGrid() {
    using var writer = new StreamWriter(ResultPath, append: false);
    writer.WriteLine(
        "side\tvertices\tfaces\truns\tcold_100_median_ms\tcold_100_min_ms\tcold_100_max_ms\tcold_100_samples_ms" +
        "\twarm_100_median_ms\twarm_100_min_ms\twarm_100_max_ms\twarm_100_samples_ms" +
        "\tcold_1_median_ms\tcold_1_min_ms\tcold_1_max_ms\tcold_1_samples_ms" +
        "\twarm_1_median_ms\twarm_1_min_ms\twarm_1_max_ms\twarm_1_samples_ms" +
        "\twarnings_100\twarnings_1");

    // Load the native library and JIT the call wrapper before timing cold factorizations.
    _ = NativeAccess.Real.Functions();
    foreach (int side in new[] { 101, 201, 317 }) {
      Bundle input100 = BuildGrid(side).Add("max_iterations", 100).Add("threshold", 0.005);
      Bundle input1 = BuildGrid(side).Add("max_iterations", 1).Add("threshold", 0.005);
      Bundle warmup = BuildGrid(side).Add("max_iterations", 0).Add("threshold", 0.005);
      _ = GspCase.Call("igmesh.planarize_quads", $"benchmark_{side}_warmup", warmup);
      NativeAccess.Real.ClearCaches();

      double[] cold100 = Measure(input100, $"benchmark_{side}_cold100", true,
                                 out int warnings100);
      double[] warm100 = Measure(input100, $"benchmark_{side}_warm100", false,
                                 out int warmWarnings100);
      Assert.Equal(warnings100, warmWarnings100);

      double[] cold1 = Measure(input1, $"benchmark_{side}_cold1", true,
                               out int warnings1);
      double[] warm1 = Measure(input1, $"benchmark_{side}_warm1", false,
                               out int warmWarnings1);
      Assert.Equal(warnings1, warmWarnings1);

      writer.WriteLine(string.Join("\t", new[] {
        side.ToString(CultureInfo.InvariantCulture),
        (side * side).ToString(CultureInfo.InvariantCulture),
        ((side - 1) * (side - 1)).ToString(CultureInfo.InvariantCulture),
        MeasuredCalls.ToString(CultureInfo.InvariantCulture),
      }.Concat(Statistics(cold100))
       .Concat(Statistics(warm100))
       .Concat(Statistics(cold1))
       .Concat(Statistics(warm1))
       .Concat(new[] {
         warnings100.ToString(CultureInfo.InvariantCulture),
         warnings1.ToString(CultureInfo.InvariantCulture),
       })));
    }
  }

  private static double[] Measure(Bundle input, string label, bool clearBeforeEach,
                                  out int warningCount) {
    var samples = new double[MeasuredCalls];
    warningCount = -1;
    for (int run = 0; run < MeasuredCalls; run++) {
      if (clearBeforeEach) {
        NativeAccess.Real.ClearCaches();
      }
      var timer = Stopwatch.StartNew();
      Bundle output = GspCase.Call(
          "igmesh.planarize_quads", $"{label}_{run}", input);
      timer.Stop();
      CheckOutput(input, output);
      if (warningCount < 0) {
        warningCount = output.Warnings.Count;
      } else {
        Assert.Equal(warningCount, output.Warnings.Count);
      }
      samples[run] = timer.Elapsed.TotalMilliseconds;
    }
    return samples;
  }

  private static string[] Statistics(double[] samples) {
    double[] sorted = (double[])samples.Clone();
    Array.Sort(sorted);
    return new[] {
      sorted[MeasuredCalls / 2].ToString("F3", CultureInfo.InvariantCulture),
      sorted[0].ToString("F3", CultureInfo.InvariantCulture),
      sorted[^1].ToString("F3", CultureInfo.InvariantCulture),
      string.Join(",", sorted.Select(value => value.ToString("F3", CultureInfo.InvariantCulture))),
    };
  }

  private static void CheckOutput(Bundle input, Bundle output) {
    double[] original = input.GetDoubles("V", 3);
    double[] planarized = output.GetDoubles("V", 3);
    Assert.Equal(original.Length, planarized.Length);
    Assert.All(planarized, value => Assert.True(double.IsFinite(value)));
    Assert.Equal(input.GetInts("F", 4), output.GetInts("F", 4));
    Assert.False(original.SequenceEqual(planarized));
  }

  private static Bundle BuildGrid(int side) {
    int cells = side - 1;
    double[] vertices = new double[side * side * 3];
    for (int j = 0; j < side; j++) {
      for (int i = 0; i < side; i++) {
        int offset = 3 * (j * side + i);
        vertices[offset] = i;
        vertices[offset + 1] = j + 0.1 * Math.Sin(0.3 * i);
        vertices[offset + 2] = 3.0 * Math.Sin(0.05 * i) * Math.Cos(0.05 * j) +
            ((i + j) % 2 == 1 ? 0.2 : 0.0);
      }
    }

    int[] faces = new int[cells * cells * 4];
    int next = 0;
    for (int j = 0; j < cells; j++) {
      for (int i = 0; i < cells; i++) {
        int a = j * side + i;
        faces[next++] = a;
        faces[next++] = a + 1;
        faces[next++] = a + side + 1;
        faces[next++] = a + side;
      }
    }
    return MeshFixtures.Mesh(vertices, side * side, faces, cells * cells, 4);
  }
}
