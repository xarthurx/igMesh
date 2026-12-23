#nullable enable

using Gsp;
using Xunit;

namespace IgMesh.Tests;

public class AutoFaceTests {
  [Fact]
  public void AutoFaceOutputsUseTheQuadDiagonalsAndCountMarkerTriangleVerticesOnce() {
    Bundle input = MeshFixtures.Mesh(
        new double[] {
          0, 0, 0,
          1, 0, 0,
          1, 1, 0.5,
          0, 1, 0,
          2, 0, 0,
          3, 0, 0,
          2, 1, 0
        }, 7,
        new[] { 0, 1, 2, 3, 4, 5, 6, 6 }, 2, 4);

    Bundle normals = Native.Call("igmesh.face_normals", input);
    double[] actualNormals = normals.GetDoubles("normals", 3);
    double inverseSqrt18 = 1.0 / System.Math.Sqrt(18.0);
    Assert.Equal(2, actualNormals.Length / 3);
    Assert.Equal(-inverseSqrt18, actualNormals[0], 12);
    Assert.Equal(-inverseSqrt18, actualNormals[1], 12);
    Assert.Equal(4.0 * inverseSqrt18, actualNormals[2], 12);
    Assert.Equal(0.0, actualNormals[3], 12);
    Assert.Equal(0.0, actualNormals[4], 12);
    Assert.Equal(1.0, actualNormals[5], 12);
    Assert.Empty(normals.Warnings);

    Bundle centers = Native.Call("igmesh.face_barycenters", input);
    double[] actualCenters = centers.GetDoubles("barycenters", 3);
    Assert.Equal(2, actualCenters.Length / 3);
    Assert.Equal(0.5, actualCenters[0], 12);
    Assert.Equal(0.5, actualCenters[1], 12);
    Assert.Equal(0.125, actualCenters[2], 12);
    Assert.Equal(7.0 / 3.0, actualCenters[3], 12);
    Assert.Equal(1.0 / 3.0, actualCenters[4], 12);
    Assert.Equal(0.0, actualCenters[5], 12);
    Assert.Empty(centers.Warnings);
  }
}
