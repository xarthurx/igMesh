#nullable enable

namespace IgMeshTrial;

internal static class EdgeMapLayout {
  internal static int[] ToV1Order(int[] faceMajor) {
    int faceCount = faceMajor.Length / 3;
    var cornerMajor = new int[faceMajor.Length];
    for (int corner = 0; corner < 3; corner++) {
      for (int face = 0; face < faceCount; face++) {
        cornerMajor[corner * faceCount + face] = faceMajor[3 * face + corner];
      }
    }
    return cornerMajor;
  }
}
