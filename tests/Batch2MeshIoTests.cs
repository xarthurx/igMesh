#nullable enable

using System;
using System.IO;
using System.Linq;
using System.Text;
using Gsp;
using Xunit;

namespace IgMesh.Tests;

public class Batch2MeshIoTests {
  private static readonly double[] Vertices = {
    0, 0, 0,
    1, 0, 0,
    0, 1, 0,
    0, 0, 1
  };

  private static readonly int[] Faces = {
    0, 1, 2,
    0, 1, 3,
    0, 3, 2,
    1, 2, 3
  };

  private static Bundle Tetrahedron() =>
      new Bundle().Add("V", Vertices, 4, 3).Add("F", Faces, 4, 3);

  [Theory]
  [InlineData("obj")]
  [InlineData("off")]
  [InlineData("stl")]
  [InlineData("wrl")]
  [InlineData("ply")]
  [InlineData("mesh")]
  public void WritesAndReadsEveryVersionOneWriterFormat(string format) {
    Bundle encoded = GspCase.Call(
        "igmesh.write_mesh", $"roundtrip_{format}_write", Tetrahedron().Add("format", format),
        loose: new[] { "data" });
    byte[] bytes = encoded.GetBytes("data", 1);
    Assert.NotEmpty(bytes);

    Bundle decoded = GspCase.Call(
        "igmesh.read_mesh", $"roundtrip_{format}_read",
        new Bundle().Add("data", bytes, bytes.Length, 1).Add("format", format));
    AssertTetrahedronSurface(decoded);
  }

  [Fact]
  public void WritesMixedQuadAndTriangleAfterPackingToTriangles() {
    double[] vertices = {
      0, 0, 0,
      2, 0, 0,
      2, 1, 0,
      0, 1, 0,
      3, 0, 0
    };
    int[] quadRows = {
      0, 1, 2, 3,
      1, 4, 2, 2
    };
    int[] faces = MeshFacePacking.PackQuadRows(quadRows, MeshFaces.Triangles, out int columns);
    Assert.Equal(3, columns);
    Assert.Equal(3, faces.Length / columns);

    Bundle encoded = GspCase.Call(
        "igmesh.write_mesh", "mixed_quad_triangle_obj_write",
        new Bundle().Add("V", vertices, 5, 3)
            .Add("F", faces, faces.Length / columns, columns)
            .Add("format", "obj"),
        loose: new[] { "data" });
    byte[] bytes = encoded.GetBytes("data", 1);
    Assert.NotEmpty(bytes);

    Bundle decoded = GspCase.Call(
        "igmesh.read_mesh", "mixed_quad_triangle_obj_read",
        new Bundle().Add("data", bytes, bytes.Length, 1).Add("format", "obj"));
    double[] readVertices = decoded.GetDoubles("V", 3);
    int[] readFaces = decoded.GetInts("F", 3);
    Assert.Equal(3, readFaces.Length / 3);
    for (int axis = 0; axis < 3; axis++) {
      double minimum = Enumerable.Range(0, readVertices.Length / 3).Min(i => readVertices[3 * i + axis]);
      double maximum = Enumerable.Range(0, readVertices.Length / 3).Max(i => readVertices[3 * i + axis]);
      Assert.Equal(0.0, minimum, 6);
      Assert.Equal(axis == 0 ? 3.0 : axis == 1 ? 1.0 : 0.0, maximum, 6);
    }
    double area = 0.0;
    for (int face = 0; face < readFaces.Length / 3; face++) {
      int a = readFaces[3 * face], b = readFaces[3 * face + 1], c = readFaces[3 * face + 2];
      double abx = readVertices[3 * b] - readVertices[3 * a];
      double aby = readVertices[3 * b + 1] - readVertices[3 * a + 1];
      double abz = readVertices[3 * b + 2] - readVertices[3 * a + 2];
      double acx = readVertices[3 * c] - readVertices[3 * a];
      double acy = readVertices[3 * c + 1] - readVertices[3 * a + 1];
      double acz = readVertices[3 * c + 2] - readVertices[3 * a + 2];
      double crossX = aby * acz - abz * acy;
      double crossY = abz * acx - abx * acz;
      double crossZ = abx * acy - aby * acx;
      area += 0.5 * Math.Sqrt(crossX * crossX + crossY * crossY + crossZ * crossZ);
    }
    Assert.Equal(2.5, area, 6);
  }

  [Fact]
  public void ReadsAsciiGmsh22TetrahedronFromMemory() {
    byte[] data = Encoding.ASCII.GetBytes(
        "$MeshFormat\n2.2 0 8\n$EndMeshFormat\n" +
        "$Nodes\n4\n1 0 0 0\n2 1 0 0\n3 0 1 0\n4 0 0 1\n$EndNodes\n" +
        "$Elements\n4\n" +
        "1 2 2 0 0 1 3 2\n" +
        "2 2 2 0 0 1 2 4\n" +
        "3 2 2 0 0 1 4 3\n" +
        "4 2 2 0 0 2 3 4\n" +
        "$EndElements\n");
    Bundle decoded = GspCase.Call(
        "igmesh.read_mesh", "msh_ascii_tetrahedron",
        new Bundle().Add("data", data, data.Length, 1).Add("format", "msh"));
    AssertTetrahedronSurface(decoded);
  }

  [Fact]
  public void ReadsAsciiGmsh22TetrahedronVolumeBoundaryFromMemory() {
    byte[] data = Encoding.ASCII.GetBytes(
        "$MeshFormat\n2.2 0 8\n$EndMeshFormat\n" +
        "$Nodes\n4\n1 0 0 0\n2 1 0 0\n3 0 1 0\n4 0 0 1\n$EndNodes\n" +
        "$Elements\n1\n1 4 2 0 0 1 2 3 4\n$EndElements\n");
    Bundle decoded = GspCase.Call(
        "igmesh.read_mesh", "msh_ascii_tetrahedron_volume",
        new Bundle().Add("data", data, data.Length, 1).Add("format", "msh"));
    AssertTetrahedronSurface(decoded);
  }

  [Fact]
  public void ReadsBinaryGmsh22TetrahedronFromMemory() {
    using var stream = new MemoryStream();
    using (var writer = new BinaryWriter(stream, Encoding.ASCII, leaveOpen: true)) {
      WriteAscii(writer, "$MeshFormat\n2.2 1 8\n");
      writer.Write(1);
      WriteAscii(writer, "\n$EndMeshFormat\n$Nodes\n4\n");
      WriteBinaryNode(writer, 1, 0, 0, 0);
      WriteBinaryNode(writer, 2, 1, 0, 0);
      WriteBinaryNode(writer, 3, 0, 1, 0);
      WriteBinaryNode(writer, 4, 0, 0, 1);
      WriteAscii(writer, "\n$EndNodes\n$Elements\n4\n");
      writer.Write(2); // Triangle element type.
      writer.Write(4); // Elements in this block.
      writer.Write(2); // Two integer tags per triangle.
      WriteBinaryTriangle(writer, 1, 1, 3, 2);
      WriteBinaryTriangle(writer, 2, 1, 2, 4);
      WriteBinaryTriangle(writer, 3, 1, 4, 3);
      WriteBinaryTriangle(writer, 4, 2, 3, 4);
      WriteAscii(writer, "\n$EndElements\n");
    }
    byte[] data = stream.ToArray();
    Bundle decoded = GspCase.Call(
        "igmesh.read_mesh", "msh_binary_tetrahedron",
        new Bundle().Add("data", data, data.Length, 1).Add("format", "msh"));
    AssertTetrahedronSurface(decoded);
  }

  [Fact]
  public void MalformedObjNamesItsFormatAndBytePosition() {
    byte[] data = Encoding.ASCII.GetBytes("v 0 0 0\nf 1 2 3\n");
    GspException error = GspCase.CallExpectError(
        "igmesh.read_mesh", "malformed_obj_face_index",
        new Bundle().Add("data", data, data.Length, 1).Add("format", "obj"), "invalid obj data at byte");
    Assert.Equal(GspStatus.FunctionError, error.Status);
    Assert.Contains("byte", error.Message, StringComparison.Ordinal);
  }

  [Fact]
  public void EmptyObjDataNamesItsFormatAndBytePosition() {
    byte[] data = Array.Empty<byte>();
    GspException error = GspCase.CallExpectError(
        "igmesh.read_mesh", "empty_obj_data",
        new Bundle().Add("data", data, 0, 1).Add("format", "obj"),
        "invalid obj data at byte 0");
    Assert.Equal(GspStatus.FunctionError, error.Status);
  }

  [Theory]
  [InlineData("obj_empty_face", "obj", "OBJ face has no vertices")]
  [InlineData("off_negative_vertex_count", "off", "negative OFF vertex count")]
  [InlineData("msh_missing_end_elements", "msh", "missing $EndElements")]
  [InlineData("ply_missing_vertex_z", "ply", "missing vertex x, y, or z properties")]
  [InlineData("ply_missing_face_indices_extra_properties", "ply", "missing a face vertex-index list")]
  [InlineData("ply_wide_list_count_type", "ply", "unsafe PLY list count type for tinyply")]
  [InlineData("ply_truncated_face_indices", "ply", "missing PLY list value")]
  [InlineData("ply_zero_tristrip_records", "ply", "PLY triangle strips are empty")]
  [InlineData("ply_short_tristrip", "ply", "shorter than three vertices")]
  public void MalformedTextFilesNameTheirFormatAndBytePosition(
      string caseName, string format, string expectedMessage) {
    byte[] data = Encoding.ASCII.GetBytes(MalformedTextFile(caseName));
    GspException error = GspCase.CallExpectError(
        "igmesh.read_mesh", caseName,
        new Bundle().Add("data", data, data.Length, 1).Add("format", format), expectedMessage);
    Assert.Equal(GspStatus.FunctionError, error.Status);
    Assert.Contains($"invalid {format} data at byte ", error.Message, StringComparison.Ordinal);
  }

  [Fact]
  public void BinaryMshBoundsTheRecordSizeBeforeReadingTags() {
    using var stream = new MemoryStream();
    using (var writer = new BinaryWriter(stream, Encoding.ASCII, leaveOpen: true)) {
      WriteAscii(writer, "$MeshFormat\n2.2 1 8\n");
      writer.Write(1);
      WriteAscii(writer, "\n$EndMeshFormat\n$Nodes\n0\n$EndNodes\n$Elements\n1\n");
      writer.Write(2); // Triangle element type.
      writer.Write(1); // One triangle record.
      writer.Write(int.MaxValue); // The tags cannot fit in this input.
    }
    byte[] data = stream.ToArray();
    GspException error = GspCase.CallExpectError(
        "igmesh.read_mesh", "msh_binary_oversized_tags",
        new Bundle().Add("data", data, data.Length, 1).Add("format", "msh"),
        "truncated binary MSH elements");
    Assert.Equal(GspStatus.FunctionError, error.Status);
    Assert.Contains("invalid msh data at byte ", error.Message, StringComparison.Ordinal);
  }

  private static string MalformedTextFile(string caseName) => caseName switch {
    "obj_empty_face" => "v 0 0 0\nf\n",
    "off_negative_vertex_count" => "OFF\n-1 0 0\n",
    "msh_missing_end_elements" =>
        "$MeshFormat\n2.2 0 8\n$EndMeshFormat\n$Nodes\n0\n$EndNodes\n$Elements\n0\n",
    "ply_missing_vertex_z" =>
        "ply\nformat ascii 1.0\nelement vertex 3\n" +
        "property double x\nproperty double y\n" +
        "element face 1\nproperty list uchar int vertex_indices\nend_header\n" +
        "0 0\n1 0\n0 1\n3 0 1 2\n",
    "ply_missing_face_indices_extra_properties" =>
        "ply\nformat ascii 1.0\nelement vertex 3\n" +
        "property double x\nproperty double y\nproperty double z\n" +
        "element face 1\nproperty int material\nend_header\n" +
        "0 0 0\n1 0 0\n0 1 0\n7\n",
    "ply_wide_list_count_type" =>
        "ply\nformat ascii 1.0\nelement vertex 3\n" +
        "property double x\nproperty double y\nproperty double z\n" +
        "element face 1\nproperty list double int vertex_indices\nend_header\n",
    "ply_truncated_face_indices" =>
        "ply\nformat ascii 1.0\nelement vertex 3\n" +
        "property double x\nproperty double y\nproperty double z\n" +
        "element face 1\nproperty list uchar int vertex_indices\nend_header\n" +
        "0 0 0\n1 0 0\n0 1 0\n3 0 1\n",
    "ply_zero_tristrip_records" =>
        "ply\nformat ascii 1.0\nelement vertex 3\n" +
        "property double x\nproperty double y\nproperty double z\n" +
        "element tristrips 0\nproperty list uchar int vertex_indices\nend_header\n" +
        "0 0 0\n1 0 0\n0 1 0\n",
    "ply_short_tristrip" =>
        "ply\nformat ascii 1.0\nelement vertex 3\n" +
        "property double x\nproperty double y\nproperty double z\n" +
        "element tristrips 1\nproperty list uchar int vertex_indices\nend_header\n" +
        "0 0 0\n1 0 0\n0 1 0\n2 0 1\n",
    _ => throw new ArgumentOutOfRangeException(nameof(caseName), caseName, null)
  };

  private static void AssertTetrahedronSurface(Bundle decoded) {
    double[] vertices = decoded.GetDoubles("V", 3);
    int[] faces = decoded.GetInts("F", 3);
    Assert.Equal(4, faces.Length / 3);
    Assert.True(vertices.Length >= 12);
    for (int axis = 0; axis < 3; axis++) {
      double minimum = Enumerable.Range(0, vertices.Length / 3).Min(i => vertices[3 * i + axis]);
      double maximum = Enumerable.Range(0, vertices.Length / 3).Max(i => vertices[3 * i + axis]);
      Assert.Equal(0.0, minimum, 6);
      Assert.Equal(1.0, maximum, 6);
    }
    double area = 0.0;
    for (int face = 0; face < faces.Length / 3; face++) {
      int a = faces[3 * face], b = faces[3 * face + 1], c = faces[3 * face + 2];
      double abx = vertices[3 * b] - vertices[3 * a];
      double aby = vertices[3 * b + 1] - vertices[3 * a + 1];
      double abz = vertices[3 * b + 2] - vertices[3 * a + 2];
      double acx = vertices[3 * c] - vertices[3 * a];
      double acy = vertices[3 * c + 1] - vertices[3 * a + 1];
      double acz = vertices[3 * c + 2] - vertices[3 * a + 2];
      double crossX = aby * acz - abz * acy;
      double crossY = abz * acx - abx * acz;
      double crossZ = abx * acy - aby * acx;
      area += 0.5 * Math.Sqrt(crossX * crossX + crossY * crossY + crossZ * crossZ);
    }
    Assert.Equal(0.5 * (3.0 + Math.Sqrt(3.0)), area, 6);
  }

  private static void WriteAscii(BinaryWriter writer, string text) =>
      writer.Write(Encoding.ASCII.GetBytes(text));

  private static void WriteBinaryNode(BinaryWriter writer, int id, double x, double y, double z) {
    writer.Write(id);
    writer.Write(x);
    writer.Write(y);
    writer.Write(z);
  }

  private static void WriteBinaryTriangle(BinaryWriter writer, int id, int a, int b, int c) {
    writer.Write(id);
    writer.Write(0); // Physical tag.
    writer.Write(0); // Elementary tag.
    writer.Write(a);
    writer.Write(b);
    writer.Write(c);
  }
}
