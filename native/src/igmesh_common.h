#pragma once

#include <algorithm>
#include <array>
#include <cstddef>
#include <cmath>
#include <cstdint>
#include <limits>
#include <numeric>
#include <stdexcept>
#include <string>
#include <tuple>
#include <utility>
#include <vector>

#include <Eigen/Core>

#include <gsp/eigen.h>
#include <gsp/gsp.h>

namespace igmesh {

inline Eigen::MatrixXd vertices(const gsp::MeshView& mesh) {
  return gsp::to_eigen<Eigen::MatrixXd>(mesh.V);
}

inline Eigen::MatrixXi faces(const gsp::MeshView& mesh) {
  return gsp::to_eigen<Eigen::MatrixXi>(mesh.F);
}

struct TriangulatedMesh {
  Eigen::MatrixXd V;
  Eigen::MatrixXi F;
  std::vector<Eigen::Index> source_face;
};

inline TriangulatedMesh triangulate_mesh(const gsp::MeshView& mesh) {
  TriangulatedMesh result;
  result.V = vertices(mesh);
  const Eigen::MatrixXi input_faces = faces(mesh);

  Eigen::Index triangle_count = 0;
  for (Eigen::Index f = 0; f < input_faces.rows(); ++f) {
    const Eigen::Index added =
        input_faces.cols() == 3 || input_faces(f, 2) == input_faces(f, 3) ? 1 : 2;
    if (triangle_count > std::numeric_limits<int>::max() - added) {
      throw std::runtime_error("mesh has too many triangles for libigl's int row indices.");
    }
    triangle_count += added;
  }

  result.F.resize(triangle_count, 3);
  result.source_face.resize(static_cast<size_t>(triangle_count));
  Eigen::Index triangle = 0;
  for (Eigen::Index f = 0; f < input_faces.rows(); ++f) {
    const int32_t a = input_faces(f, 0);
    const int32_t b = input_faces(f, 1);
    const int32_t c = input_faces(f, 2);
    result.F.row(triangle) << a, b, c;
    result.source_face[static_cast<size_t>(triangle)] = f;
    ++triangle;

    if (input_faces.cols() == 4 && input_faces(f, 2) != input_faces(f, 3)) {
      const int32_t d = input_faces(f, 3);
      result.F.row(triangle) << a, c, d;
      result.source_face[static_cast<size_t>(triangle)] = f;
      ++triangle;
    }
  }
  return result;
}

struct GeometryTransform {
  Eigen::RowVector3d center = Eigen::RowVector3d::Zero();
  double extent_mantissa = 0.0;
  int binary_exponent = 0;

  bool normalize(const Eigen::MatrixXd& V, Eigen::MatrixXd& normalized) {
    if (V.rows() == 0 || !V.allFinite()) {
      return false;
    }

    const Eigen::RowVector3d minimum = V.colwise().minCoeff();
    const Eigen::RowVector3d maximum = V.colwise().maxCoeff();
    for (Eigen::Index axis = 0; axis < 3; ++axis) {
      const double low = minimum(axis);
      const double high = maximum(axis);
      center(axis) = std::signbit(low) != std::signbit(high)
          ? low * 0.5 + high * 0.5
          : low + (high - low) * 0.5;
    }

    double max_deviation = 0.0;
    for (Eigen::Index row = 0; row < V.rows(); ++row) {
      for (Eigen::Index axis = 0; axis < 3; ++axis) {
        const double deviation = V(row, axis) - center(axis);
        if (!std::isfinite(deviation)) {
          return false;
        }
        max_deviation = std::max(max_deviation, std::abs(deviation));
      }
    }
    if (max_deviation == 0.0) {
      return false;
    }

    binary_exponent = std::ilogb(max_deviation);
    extent_mantissa = std::scalbn(max_deviation, -binary_exponent);
    if (!std::isfinite(extent_mantissa) || extent_mantissa <= 0.0) {
      return false;
    }

    normalized.resize(V.rows(), 3);
    for (Eigen::Index row = 0; row < V.rows(); ++row) {
      for (Eigen::Index axis = 0; axis < 3; ++axis) {
        const double deviation = V(row, axis) - center(axis);
        normalized(row, axis) =
            std::scalbn(deviation, -binary_exponent) / extent_mantissa;
      }
    }
    return normalized.allFinite();
  }

  bool restore(const Eigen::MatrixXd& normalized, Eigen::MatrixXd& V) const {
    V.resize(normalized.rows(), 3);
    for (Eigen::Index row = 0; row < normalized.rows(); ++row) {
      for (Eigen::Index axis = 0; axis < 3; ++axis) {
        const double deviation = std::scalbn(
            normalized(row, axis) * extent_mantissa, binary_exponent);
        V(row, axis) = center(axis) + deviation;
      }
    }
    return V.allFinite();
  }

  double rescale_curvature(double value) const {
    if (!std::isfinite(value) || value == 0.0) {
      return value;
    }
    int value_exponent = 0;
    int extent_exponent = 0;
    const double value_fraction = std::frexp(value, &value_exponent);
    const double extent_fraction = std::frexp(extent_mantissa, &extent_exponent);
    const int result_exponent = value_exponent - extent_exponent - binary_exponent;
    return std::scalbn(value_fraction / extent_fraction, result_exponent);
  }
};

struct TriangleTopology {
  size_t boundary_edges = 0;
  size_t nonmanifold_edges = 0;
  size_t inconsistent_edges = 0;
  size_t nonmanifold_vertices = 0;
  std::vector<uint8_t> boundary_vertices;
  std::vector<uint8_t> boundary_face_corners;
  std::vector<uint8_t> nonmanifold_edge_vertices;
  std::vector<uint8_t> nonmanifold_link_vertices;

  bool is_closed_oriented_manifold() const {
    return boundary_edges == 0 && nonmanifold_edges == 0 &&
        inconsistent_edges == 0 && nonmanifold_vertices == 0;
  }
};

struct TriangleEdgeUse {
  uint64_t key;
  int32_t face;
  uint8_t corner;
  int8_t direction;
};

inline void sort_triangle_edge_uses(std::vector<TriangleEdgeUse>& edges,
                                    size_t vertex_count) {
  // Counting sort groups by low endpoint. The face graph has small local edge buckets.
  std::vector<size_t> offsets(vertex_count + 1, 0);
  for (const TriangleEdgeUse& edge : edges) {
    const size_t low = static_cast<size_t>(edge.key >> 32);
    ++offsets[low + 1];
  }
  for (size_t vertex = 0; vertex < vertex_count; ++vertex) {
    offsets[vertex + 1] += offsets[vertex];
  }
  std::vector<TriangleEdgeUse> scratch(edges.size());
  std::vector<size_t> next(offsets.begin(), offsets.end() - 1);
  for (const TriangleEdgeUse& edge : edges) {
    const size_t low = static_cast<size_t>(edge.key >> 32);
    scratch[next[low]++] = edge;
  }
  edges.swap(scratch);
  for (size_t low = 0; low < vertex_count; ++low) {
    const auto begin = edges.begin() + static_cast<std::ptrdiff_t>(offsets[low]);
    const auto end = edges.begin() + static_cast<std::ptrdiff_t>(offsets[low + 1]);
    std::sort(begin, end, [](const TriangleEdgeUse& first,
                            const TriangleEdgeUse& second) {
      return (first.key & 0xffffffffu) < (second.key & 0xffffffffu);
    });
  }
}

inline TriangleTopology analyze_triangle_topology(const Eigen::MatrixXi& F,
                                                  size_t vertex_count,
                                                  bool collect_boundary_corners = false) {
  TriangleTopology result;
  result.boundary_vertices.assign(vertex_count, 0);
  if (collect_boundary_corners) {
    result.boundary_face_corners.assign(static_cast<size_t>(F.rows()) * 3, 0);
  }
  result.nonmanifold_edge_vertices.assign(vertex_count, 0);
  result.nonmanifold_link_vertices.assign(vertex_count, 0);

  const size_t corner_count = static_cast<size_t>(F.rows()) * 3;
  std::vector<TriangleEdgeUse> edges;
  edges.reserve(corner_count);
  for (Eigen::Index face = 0; face < F.rows(); ++face) {
    for (int32_t corner = 0; corner < 3; ++corner) {
      const int32_t from = F(face, corner);
      const int32_t to = F(face, (corner + 1) % 3);
      const int32_t first = to;
      const int32_t second = F(face, (corner + 2) % 3);
      if (first == second) {
        result.nonmanifold_link_vertices[static_cast<size_t>(from)] = 1;
      }
      const uint32_t low = static_cast<uint32_t>(std::min(from, to));
      const uint32_t high = static_cast<uint32_t>(std::max(from, to));
      edges.push_back({(static_cast<uint64_t>(low) << 32) | high,
                       static_cast<int32_t>(face), static_cast<uint8_t>(corner),
                       static_cast<int8_t>(from <= to ? 1 : -1)});
    }
  }

  sort_triangle_edge_uses(edges, vertex_count);

  std::vector<size_t> parent(corner_count);
  std::iota(parent.begin(), parent.end(), size_t{0});
  std::vector<uint8_t> rank(corner_count, 0);
  const auto root = [&parent](size_t corner) {
    size_t current = corner;
    while (parent[current] != current) {
      current = parent[current];
    }
    while (parent[corner] != corner) {
      const size_t next = parent[corner];
      parent[corner] = current;
      corner = next;
    }
    return current;
  };
  const auto join = [&parent, &rank, &root](size_t first, size_t second) {
    size_t first_root = root(first);
    size_t second_root = root(second);
    if (first_root == second_root) {
      return;
    }
    if (rank[first_root] < rank[second_root]) {
      std::swap(first_root, second_root);
    }
    parent[second_root] = first_root;
    if (rank[first_root] == rank[second_root]) {
      ++rank[first_root];
    }
  };

  std::vector<size_t> boundary_degree(vertex_count, 0);
  const auto corner_at_vertex = [&F](const TriangleEdgeUse& edge, int32_t vertex) {
    const int32_t next_corner = (edge.corner + 1) % 3;
    const size_t from = static_cast<size_t>(edge.face) * 3 + edge.corner;
    const size_t to = static_cast<size_t>(edge.face) * 3 + next_corner;
    return F(edge.face, edge.corner) == vertex ? from : to;
  };

  for (size_t begin = 0; begin < edges.size();) {
    size_t end = begin + 1;
    int direction_sum = edges[begin].direction;
    while (end < edges.size() && edges[end].key == edges[begin].key) {
      direction_sum += edges[end].direction;
      ++end;
    }
    const size_t incidence_count = end - begin;
    if (incidence_count == 1) {
      ++result.boundary_edges;
      if (collect_boundary_corners) {
        const size_t corner = static_cast<size_t>(edges[begin].face) * 3 +
            edges[begin].corner;
        result.boundary_face_corners[corner] = 1;
      }
      const size_t low = static_cast<size_t>(edges[begin].key >> 32);
      const size_t high = static_cast<size_t>(edges[begin].key & 0xffffffffu);
      result.boundary_vertices[low] = 1;
      result.boundary_vertices[high] = 1;
      ++boundary_degree[low];
      ++boundary_degree[high];
    } else if (incidence_count > 2) {
      ++result.nonmanifold_edges;
      for (size_t i = begin; i < end; ++i) {
        const size_t low = static_cast<size_t>(edges[i].key >> 32);
        const size_t high = static_cast<size_t>(edges[i].key & 0xffffffffu);
        result.nonmanifold_edge_vertices[low] = 1;
        result.nonmanifold_edge_vertices[high] = 1;
        result.nonmanifold_link_vertices[low] = 1;
        result.nonmanifold_link_vertices[high] = 1;
      }
    } else {
      if (direction_sum != 0) {
        ++result.inconsistent_edges;
      }
      const TriangleEdgeUse& first = edges[begin];
      const TriangleEdgeUse& second = edges[begin + 1];
      const int32_t low = static_cast<int32_t>(first.key >> 32);
      const int32_t high = static_cast<int32_t>(first.key & 0xffffffffu);
      join(corner_at_vertex(first, low), corner_at_vertex(second, low));
      join(corner_at_vertex(first, high), corner_at_vertex(second, high));
    }
    begin = end;
  }

  std::vector<size_t> link_components(vertex_count, 0);
  std::vector<int32_t> root_vertex(corner_count, -1);
  for (Eigen::Index face = 0; face < F.rows(); ++face) {
    for (int32_t corner = 0; corner < 3; ++corner) {
      const size_t corner_id = static_cast<size_t>(face) * 3 + corner;
      const size_t component = root(corner_id);
      const int32_t vertex = F(face, corner);
      int32_t& owner = root_vertex[component];
      if (owner < 0) {
        owner = vertex;
        ++link_components[static_cast<size_t>(vertex)];
      }
    }
  }
  for (size_t vertex = 0; vertex < vertex_count; ++vertex) {
    if (link_components[vertex] == 0) {
      continue;
    }
    bool nonmanifold = boundary_degree[vertex] != 0 && boundary_degree[vertex] != 2;
    nonmanifold = nonmanifold || link_components[vertex] != 1;
    if (nonmanifold) {
      result.nonmanifold_link_vertices[vertex] = 1;
    }
    result.nonmanifold_vertices += result.nonmanifold_link_vertices[vertex] ? 1 : 0;
  }
  return result;
}

inline std::array<double, 3> cross3(const Eigen::RowVector3d& a,
                                    const Eigen::RowVector3d& b,
                                    const Eigen::RowVector3d& c) {
  const double ux = b.x() - a.x();
  const double uy = b.y() - a.y();
  const double uz = b.z() - a.z();
  const double vx = c.x() - a.x();
  const double vy = c.y() - a.y();
  const double vz = c.z() - a.z();
  return {uy * vz - uz * vy, uz * vx - ux * vz, ux * vy - uy * vx};
}

inline double triangle_area(const Eigen::MatrixXd& V, int32_t a, int32_t b, int32_t c) {
  const auto cross = cross3(V.row(a), V.row(b), V.row(c));
  return 0.5 * std::hypot(cross[0], cross[1], cross[2]);
}

inline void add_empty_samples(gsp::Writer& out) {
  out.add_f64("P", nullptr, 0, 3);
  out.add_i32("face", nullptr, 0, 1);
}

}
