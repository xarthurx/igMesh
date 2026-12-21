#include <algorithm>
#include <array>
#include <cmath>
#include <cstdint>
#include <limits>
#include <string>
#include <tuple>
#include <vector>

#include <igl/PI.h>

#include <gsp/eigen.h>
#include <gsp/gsp.h>

#include "igmesh_common.h"

namespace {

struct TriangleGeometry {
  Eigen::MatrixXd normals;
  Eigen::VectorXd areas;
  std::vector<bool> defined;
};

struct VertexFaceAdjacency {
  std::vector<size_t> offsets;
  std::vector<int32_t> faces;
};

struct EdgeRecord {
  int32_t low;
  int32_t high;
  int32_t face;
  int32_t opposite_corner;
};

Eigen::RowVector3d cross3(const Eigen::RowVector3d& a,
                          const Eigen::RowVector3d& b) {
  return Eigen::RowVector3d(
      a.y() * b.z() - a.z() * b.y(),
      a.z() * b.x() - a.x() * b.z(),
      a.x() * b.y() - a.y() * b.x());
}

bool face_normal(const Eigen::MatrixXd& V,
                 const Eigen::MatrixXi& F,
                 Eigen::Index face,
                 Eigen::RowVector3d& normal) {
  const int32_t a = F(face, 0);
  const int32_t b = F(face, 1);
  const int32_t c = F(face, 2);
  const int32_t d = F.cols() == 4 ? F(face, 3) : c;
  const Eigen::RowVector3d first_diagonal = V.row(c) - V.row(a);
  const Eigen::RowVector3d second_diagonal = V.row(d) - V.row(b);
  const Eigen::RowVector3d cross = cross3(first_diagonal, second_diagonal);
  const double length = std::hypot(cross.x(), cross.y(), cross.z());
  if (!cross.allFinite() || !std::isfinite(length) || length == 0.0) {
    return false;
  }
  normal = cross / length;
  return normal.allFinite();
}

TriangleGeometry make_triangle_geometry(const Eigen::MatrixXd& V,
                                        const Eigen::MatrixXi& F) {
  TriangleGeometry result{
      Eigen::MatrixXd::Zero(F.rows(), 3),
      Eigen::VectorXd::Zero(F.rows()),
      std::vector<bool>(static_cast<size_t>(F.rows()), false)};
  for (Eigen::Index face = 0; face < F.rows(); ++face) {
    const int32_t a = F(face, 0);
    const int32_t b = F(face, 1);
    const int32_t c = F(face, 2);
    const Eigen::RowVector3d first = V.row(b) - V.row(a);
    const Eigen::RowVector3d second = V.row(c) - V.row(a);
    const Eigen::RowVector3d cross = cross3(first, second);
    const double twice_area = std::hypot(cross.x(), cross.y(), cross.z());
    if (!cross.allFinite() || !std::isfinite(twice_area) || twice_area == 0.0) {
      continue;
    }
    result.normals.row(face) = cross / twice_area;
    result.areas(face) = twice_area * 0.5;
    result.defined[static_cast<size_t>(face)] =
        result.normals.row(face).allFinite() && std::isfinite(result.areas(face));
  }
  return result;
}

VertexFaceAdjacency make_vertex_face_adjacency(const Eigen::MatrixXi& F,
                                               Eigen::Index vertex_count) {
  VertexFaceAdjacency adjacency;
  adjacency.offsets.resize(static_cast<size_t>(vertex_count) + 1, 0);
  for (Eigen::Index face = 0; face < F.rows(); ++face) {
    for (Eigen::Index corner = 0; corner < 3; ++corner) {
      ++adjacency.offsets[static_cast<size_t>(F(face, corner)) + 1];
    }
  }
  for (size_t vertex = 0; vertex + 1 < adjacency.offsets.size(); ++vertex) {
    adjacency.offsets[vertex + 1] += adjacency.offsets[vertex];
  }
  adjacency.faces.resize(adjacency.offsets.back());
  std::vector<size_t> next(adjacency.offsets.begin(), adjacency.offsets.end() - 1);
  for (Eigen::Index face = 0; face < F.rows(); ++face) {
    for (Eigen::Index corner = 0; corner < 3; ++corner) {
      const size_t vertex = static_cast<size_t>(F(face, corner));
      adjacency.faces[next[vertex]++] = static_cast<int32_t>(face);
    }
  }
  return adjacency;
}

void warn_undefined(gsp::Writer& out,
                    const std::string& function,
                    size_t count,
                    const char* singular,
                    const char* plural,
                    const char* reason) {
  if (count == 0) {
    return;
  }
  out.warn(function + ": " + std::to_string(count) + " " +
           (count == 1 ? singular : plural) + " " + reason + ".");
}

Eigen::MatrixXd undefined_vectors(Eigen::Index rows) {
  return Eigen::MatrixXd::Constant(
      rows, 3, std::numeric_limits<double>::quiet_NaN());
}

}  // namespace

// Computes area weighted vertex normals. Replaces IGM_vert_normals; v2 returns NaN for vertices without a defined normal.
GSP_FUNCTION("igmesh.vertex_normals", in, out,
             gsp::input_mesh().triangles(),
             gsp::output_vectors("normals").rows_of("V").any_value()) {
  const gsp::MeshView input = gsp::read_mesh(in);
  const Eigen::MatrixXd V = igmesh::vertices(input);
  const Eigen::MatrixXi F = igmesh::faces(input);
  Eigen::MatrixXd sums = Eigen::MatrixXd::Zero(V.rows(), 3);
  std::vector<size_t> incident_area_faces(static_cast<size_t>(V.rows()), 0);

  for (Eigen::Index face = 0; face < F.rows(); ++face) {
    const int32_t a = F(face, 0);
    const int32_t b = F(face, 1);
    const int32_t c = F(face, 2);
    const Eigen::RowVector3d first = V.row(b) - V.row(a);
    const Eigen::RowVector3d second = V.row(c) - V.row(a);
    const Eigen::RowVector3d area_normal = cross3(first, second);
    if (!area_normal.allFinite() ||
        std::hypot(area_normal.x(), area_normal.y(), area_normal.z()) == 0.0) {
      continue;
    }
    for (const int32_t vertex : {a, b, c}) {
      sums.row(vertex) += area_normal;
      ++incident_area_faces[static_cast<size_t>(vertex)];
    }
  }

  Eigen::MatrixXd normals = undefined_vectors(V.rows());
  size_t no_area_vertices = 0;
  size_t cancelled_vertices = 0;
  size_t nonfinite_results = 0;
  for (Eigen::Index vertex = 0; vertex < V.rows(); ++vertex) {
    if (incident_area_faces[static_cast<size_t>(vertex)] == 0) {
      ++no_area_vertices;
      continue;
    }
    const Eigen::RowVector3d sum = sums.row(vertex);
    const double length = std::hypot(sum.x(), sum.y(), sum.z());
    if (!sum.allFinite() || !std::isfinite(length)) {
      ++nonfinite_results;
    } else if (length == 0.0) {
      ++cancelled_vertices;
    } else {
      normals.row(vertex) = sum / length;
    }
  }

  warn_undefined(out, "vertex_normals", no_area_vertices,
                 "vertex normal is undefined", "vertex normals are undefined",
                 "because no incident triangle has nonzero area");
  warn_undefined(out, "vertex_normals", cancelled_vertices,
                 "vertex normal is undefined", "vertex normals are undefined",
                 "because area weighted incident normals cancel");
  warn_undefined(out, "vertex_normals", nonfinite_results,
                 "vertex normal is undefined", "vertex normals are undefined",
                 "because the computed normal is not finite");
  gsp::add(out, "normals", normals);
}

// Computes the unit normal of each input face. Replaces IGM_face_normals; v2 accepts quads and uses their diagonal cross product.
GSP_FUNCTION("igmesh.face_normals", in, out,
             gsp::input_mesh(),
             gsp::output_vectors("normals").rows_of("F").any_value()) {
  const gsp::MeshView input = gsp::read_mesh(in);
  const Eigen::MatrixXd V = igmesh::vertices(input);
  const Eigen::MatrixXi F = igmesh::faces(input);
  Eigen::MatrixXd normals = undefined_vectors(F.rows());
  size_t zero_area_faces = 0;
  size_t nonfinite_results = 0;
  for (Eigen::Index face = 0; face < F.rows(); ++face) {
    Eigen::RowVector3d normal;
    if (face_normal(V, F, face, normal)) {
      normals.row(face) = normal;
    } else {
      const int32_t a = F(face, 0);
      const int32_t b = F(face, 1);
      const int32_t c = F(face, 2);
      const int32_t d = F.cols() == 4 ? F(face, 3) : c;
      const Eigen::RowVector3d first = V.row(c) - V.row(a);
      const Eigen::RowVector3d second = V.row(d) - V.row(b);
      const Eigen::RowVector3d cross = cross3(first, second);
      if (cross.allFinite() && std::hypot(cross.x(), cross.y(), cross.z()) == 0.0) {
        ++zero_area_faces;
      } else {
        ++nonfinite_results;
      }
    }
  }
  warn_undefined(out, "face_normals", zero_area_faces,
                 "face normal is undefined", "face normals are undefined",
                 "because the input face has zero area");
  warn_undefined(out, "face_normals", nonfinite_results,
                 "face normal is undefined", "face normals are undefined",
                 "because the computed normal is not finite");
  gsp::add(out, "normals", normals);
}

// Computes one smoothed normal per triangle corner. Replaces IGM_corner_normals; v2 returns separate corner arrays and NaN for undefined normals.
GSP_FUNCTION("igmesh.corner_normals", in, out,
             gsp::input_mesh().triangles(),
             gsp::input_scalar("threshold", gsp::f64)
                 .range(0.0, 180.0)  // 180 degrees covers the full normal-angle range.
                 .optional(),
             gsp::output_vectors("corner0").rows_of("F").any_value(),
             gsp::output_vectors("corner1").rows_of("F").any_value(),
             gsp::output_vectors("corner2").rows_of("F").any_value()) {
  const gsp::MeshView input = gsp::read_mesh(in);
  const Eigen::MatrixXd V = igmesh::vertices(input);
  const Eigen::MatrixXi F = igmesh::faces(input);
  const TriangleGeometry geometry = make_triangle_geometry(V, F);
  const VertexFaceAdjacency adjacency = make_vertex_face_adjacency(F, V.rows());
  const double threshold = in.has("threshold") ? in.scalar<double>("threshold") : 10.0;
  const double cosine_threshold = std::cos(threshold * igl::PI / 180.0);
  std::array<Eigen::MatrixXd, 3> corners{
      undefined_vectors(F.rows()), undefined_vectors(F.rows()), undefined_vectors(F.rows())};
  size_t zero_area_corners = 0;
  size_t cancelled_corners = 0;
  size_t nonfinite_results = 0;

  for (Eigen::Index face = 0; face < F.rows(); ++face) {
    if (!geometry.defined[static_cast<size_t>(face)]) {
      zero_area_corners += 3;
      continue;
    }
    for (Eigen::Index corner = 0; corner < 3; ++corner) {
      const int32_t vertex = F(face, corner);
      Eigen::RowVector3d sum = Eigen::RowVector3d::Zero();
      if (threshold == 0.0 || cosine_threshold >= 1.0) {
        sum = geometry.normals.row(face);
      } else {
        int32_t previous_face = -1;
        for (size_t index = adjacency.offsets[static_cast<size_t>(vertex)];
             index < adjacency.offsets[static_cast<size_t>(vertex) + 1]; ++index) {
          const int32_t adjacent = adjacency.faces[index];
          if (adjacent == previous_face) {
            continue;
          }
          previous_face = adjacent;
          if (!geometry.defined[static_cast<size_t>(adjacent)] ||
              geometry.normals.row(face).dot(geometry.normals.row(adjacent)) <=
                  cosine_threshold) {
            continue;
          }
          sum += geometry.areas(adjacent) * geometry.normals.row(adjacent);
        }
      }

      const double length = std::hypot(sum.x(), sum.y(), sum.z());
      if (!sum.allFinite() || !std::isfinite(length)) {
        ++nonfinite_results;
      } else if (length == 0.0) {
        ++cancelled_corners;
      } else {
        corners[static_cast<size_t>(corner)].row(face) = sum / length;
      }
    }
  }

  warn_undefined(out, "corner_normals", zero_area_corners,
                 "corner normal is undefined", "corner normals are undefined",
                 "because its triangle has zero area");
  warn_undefined(out, "corner_normals", cancelled_corners,
                 "corner normal is undefined", "corner normals are undefined",
                 "because threshold filtered incident normals cancel");
  warn_undefined(out, "corner_normals", nonfinite_results,
                 "corner normal is undefined", "corner normals are undefined",
                 "because the computed normal is not finite");
  gsp::add(out, "corner0", corners[0]);
  gsp::add(out, "corner1", corners[1]);
  gsp::add(out, "corner2", corners[2]);
}

// Each edge runs from the smaller vertex index to the larger vertex index.
// edge_map has one row per face. Each row stores its three opposite-corner edges.
// Computes a weighted normal for each unique triangle edge. Replaces IGM_edge_normals.
GSP_FUNCTION("igmesh.edge_normals", in, out,
             gsp::input_mesh().triangles(),
             gsp::input_scalar("weighting", gsp::i32)
                 .range(0, 1)  // Maximum 1 keeps the uniform and area modes supported by v1.
                 .optional(),
             gsp::output_vectors("edge_normals").rows_of("edges").any_value(),
             gsp::output("edges", gsp::i32).cols(2).index_of("V"),
             gsp::output("edge_map", gsp::i32).cols(3).rows_of("F").index_of("edges")) {
  const gsp::MeshView input = gsp::read_mesh(in);
  const Eigen::MatrixXd V = igmesh::vertices(input);
  const Eigen::MatrixXi F = igmesh::faces(input);
  const TriangleGeometry geometry = make_triangle_geometry(V, F);
  const int32_t weighting = in.has("weighting") ? in.scalar<int32_t>("weighting") : 1;

  std::vector<EdgeRecord> records;
  records.reserve(static_cast<size_t>(F.rows()) * 3);
  for (Eigen::Index face = 0; face < F.rows(); ++face) {
    for (int32_t corner = 0; corner < 3; ++corner) {
      const int32_t first = F(face, (corner + 1) % 3);
      const int32_t second = F(face, (corner + 2) % 3);
      records.push_back({std::min(first, second), std::max(first, second),
                          static_cast<int32_t>(face), corner});
    }
  }
  std::sort(records.begin(), records.end(), [](const EdgeRecord& a, const EdgeRecord& b) {
    return std::tie(a.low, a.high, a.face, a.opposite_corner) <
        std::tie(b.low, b.high, b.face, b.opposite_corner);
  });

  size_t unique_edges = 0;
  for (size_t begin = 0; begin < records.size();) {
    ++unique_edges;
    size_t end = begin + 1;
    while (end < records.size() && records[end].low == records[begin].low &&
           records[end].high == records[begin].high) {
      ++end;
    }
    begin = end;
  }

  Eigen::MatrixXi edges(static_cast<Eigen::Index>(unique_edges), 2);
  Eigen::MatrixXi edge_map(F.rows(), 3);
  Eigen::MatrixXd normals = undefined_vectors(static_cast<Eigen::Index>(unique_edges));
  size_t no_area_edges = 0;
  size_t cancelled_edges = 0;
  size_t nonfinite_results = 0;
  size_t edge_index = 0;
  for (size_t begin = 0; begin < records.size();) {
    size_t end = begin + 1;
    while (end < records.size() && records[end].low == records[begin].low &&
           records[end].high == records[begin].high) {
      ++end;
    }
    edges(static_cast<Eigen::Index>(edge_index), 0) = records[begin].low;
    edges(static_cast<Eigen::Index>(edge_index), 1) = records[begin].high;

    Eigen::RowVector3d sum = Eigen::RowVector3d::Zero();
    bool has_area_face = false;
    int32_t previous_face = -1;
    for (size_t record = begin; record < end; ++record) {
      const EdgeRecord& edge = records[record];
      edge_map(edge.face, edge.opposite_corner) = static_cast<int32_t>(edge_index);
      if (edge.face == previous_face) {
        continue;
      }
      previous_face = edge.face;
      if (!geometry.defined[static_cast<size_t>(edge.face)]) {
        continue;
      }
      const double weight = weighting == 0 ? 1.0 : geometry.areas(edge.face);
      sum += weight * geometry.normals.row(edge.face);
      has_area_face = true;
    }

    if (!has_area_face) {
      ++no_area_edges;
    } else {
      const double length = std::hypot(sum.x(), sum.y(), sum.z());
      if (!sum.allFinite() || !std::isfinite(length)) {
        ++nonfinite_results;
      } else if (length == 0.0) {
        ++cancelled_edges;
      } else {
        normals.row(static_cast<Eigen::Index>(edge_index)) = sum / length;
      }
    }
    ++edge_index;
    begin = end;
  }

  warn_undefined(out, "edge_normals", no_area_edges,
                 "edge normal is undefined", "edge normals are undefined",
                 "because no incident triangle has nonzero area");
  warn_undefined(out, "edge_normals", cancelled_edges,
                 "edge normal is undefined", "edge normals are undefined",
                 "because weighted incident normals cancel");
  warn_undefined(out, "edge_normals", nonfinite_results,
                 "edge normal is undefined", "edge normals are undefined",
                 "because the computed normal is not finite");
  gsp::add(out, "edge_normals", normals);
  gsp::add(out, "edges", edges);
  gsp::add(out, "edge_map", edge_map);
}
