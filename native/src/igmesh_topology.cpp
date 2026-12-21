#include <algorithm>
#include <cstdint>
#include <limits>
#include <queue>
#include <string>
#include <tuple>
#include <utility>
#include <vector>

#include <igl/boundary_facets.h>
#include <igl/vertex_triangle_adjacency.h>

#include <gsp/gsp.h>
#include <gsp/eigen.h>

#include "igmesh_common.h"

// Returns sorted neighbors along face edges. Includes empty lists for unused vertices and removes links from a vertex to itself.
GSP_FUNCTION("igmesh.vertex_adjacency", in, out,
             gsp::input_mesh().any_value(),
             gsp::output_ragged("adjacency").rows_of("V").index_of("V")) {
  const gsp::MeshView mesh = gsp::read_mesh(in);
  std::vector<std::vector<int32_t>> adjacency(mesh.V.rows);
  for (size_t f = 0; f < mesh.F.rows; ++f) {
    for (size_t k = 0; k < mesh.F.cols; ++k) {
      const int32_t a = mesh.F(f, k);
      const int32_t b = mesh.F(f, (k + 1) % mesh.F.cols);
      if (a == b) {
        continue;
      }
      adjacency[static_cast<size_t>(a)].push_back(b);
      adjacency[static_cast<size_t>(b)].push_back(a);
    }
  }
  for (auto& neighbors : adjacency) {
    std::sort(neighbors.begin(), neighbors.end());
    neighbors.erase(std::unique(neighbors.begin(), neighbors.end()), neighbors.end());
  }
  out.add_ragged_i32("adjacency", adjacency);
}

namespace {

struct TriangleSide {
  int32_t low;
  int32_t high;
  int32_t face;
  int32_t edge_corner;
  int32_t from;
  int32_t to;
};

std::vector<TriangleSide> triangle_edge_sides(const Eigen::MatrixXi& F) {
  std::vector<TriangleSide> sides;
  sides.reserve(static_cast<size_t>(F.rows()) * 3);
  for (Eigen::Index f = 0; f < F.rows(); ++f) {
    for (int32_t c = 0; c < 3; ++c) {
      const int32_t from = F(f, c);
      const int32_t to = F(f, (c + 1) % 3);
      sides.push_back({std::min(from, to), std::max(from, to),
                       static_cast<int32_t>(f), c, from, to});
    }
  }
  std::sort(sides.begin(), sides.end(), [](const TriangleSide& a, const TriangleSide& b) {
    return std::tie(a.low, a.high, a.face, a.edge_corner) <
        std::tie(b.low, b.high, b.face, b.edge_corner);
  });
  return sides;
}

std::vector<std::vector<int32_t>> simple_boundary_cycles(
    const Eigen::MatrixXi& F,
    size_t vertex_count,
    size_t& omitted_vertex_count) {
  struct EdgeRecord {
    int32_t low;
    int32_t high;
    int32_t from;
    int32_t to;
  };
  std::vector<EdgeRecord> edges;
  edges.reserve(static_cast<size_t>(F.rows()) * 3);
  for (Eigen::Index face = 0; face < F.rows(); ++face) {
    for (int32_t corner = 0; corner < 3; ++corner) {
      const int32_t from = F(face, corner);
      const int32_t to = F(face, (corner + 1) % 3);
      edges.push_back({std::min(from, to), std::max(from, to), from, to});
    }
  }
  std::sort(edges.begin(), edges.end(), [](const EdgeRecord& a, const EdgeRecord& b) {
    return std::tie(a.low, a.high, a.from, a.to) <
        std::tie(b.low, b.high, b.from, b.to);
  });

  std::vector<std::vector<int32_t>> adjacency(vertex_count);
  std::vector<std::vector<int32_t>> outgoing(vertex_count);
  std::vector<size_t> incoming_count(vertex_count, 0);
  for (size_t begin = 0; begin < edges.size();) {
    size_t end = begin + 1;
    while (end < edges.size() && edges[end].low == edges[begin].low &&
           edges[end].high == edges[begin].high) {
      ++end;
    }
    if (end - begin == 1) {
      const EdgeRecord& side = edges[begin];
      adjacency[static_cast<size_t>(side.from)].push_back(side.to);
      adjacency[static_cast<size_t>(side.to)].push_back(side.from);
      outgoing[static_cast<size_t>(side.from)].push_back(side.to);
      ++incoming_count[static_cast<size_t>(side.to)];
    }
    begin = end;
  }

  std::vector<std::vector<int32_t>> loops;
  std::vector<uint8_t> seen(vertex_count, 0);
  for (size_t seed = 0; seed < vertex_count; ++seed) {
    if (adjacency[seed].empty() || seen[seed]) {
      continue;
    }
    std::vector<int32_t> component;
    std::vector<int32_t> pending{static_cast<int32_t>(seed)};
    seen[seed] = 1;
    for (size_t next = 0; next < pending.size(); ++next) {
      const int32_t vertex = pending[next];
      component.push_back(vertex);
      for (const int32_t neighbor : adjacency[static_cast<size_t>(vertex)]) {
        const size_t neighbor_index = static_cast<size_t>(neighbor);
        if (!seen[neighbor_index]) {
          seen[neighbor_index] = 1;
          pending.push_back(neighbor);
        }
      }
    }

    bool simple_cycle = component.size() >= 3;
    for (const int32_t vertex : component) {
      const size_t index = static_cast<size_t>(vertex);
      if (outgoing[index].size() != 1 || incoming_count[index] != 1 ||
          outgoing[index].front() == vertex) {
        simple_cycle = false;
        break;
      }
    }
    if (!simple_cycle) {
      omitted_vertex_count += component.size();
      continue;
    }

    const int32_t start = *std::min_element(component.begin(), component.end());
    std::vector<int32_t> loop;
    loop.reserve(component.size());
    int32_t current = start;
    bool closed = false;
    for (size_t step = 0; step < component.size(); ++step) {
      loop.push_back(current);
      const int32_t next = outgoing[static_cast<size_t>(current)].front();
      if (next == start) {
        closed = loop.size() == component.size();
        break;
      }
      current = next;
    }
    if (closed) {
      loops.push_back(std::move(loop));
    } else {
      omitted_vertex_count += component.size();
    }
  }
  return loops;
}

}  // namespace

// Returns incident triangle rows and local corner indices. Replaces IGM_vert_tri_adjacency; the v1 adapter split quads first.
// The paired lists have equal lengths. Each corner index is 0–2.
GSP_FUNCTION("igmesh.vertex_triangle_adjacency", in, out,
             gsp::input_mesh().triangles().any_value(),
             gsp::output_ragged("face").rows_of("V").index_of("F"),
             gsp::output_ragged("corner").rows_of("V")) {
  const gsp::MeshView mesh = gsp::read_mesh(in);
  const Eigen::MatrixXi F = igmesh::faces(mesh);
  std::vector<std::vector<int32_t>> face_adjacency;
  std::vector<std::vector<int32_t>> corner_adjacency;
  // Libigl expects valid triangle indices and a vertex count that fits its int parameter.
  if (mesh.V.rows > std::numeric_limits<int>::max() ||
      F.rows() > std::numeric_limits<int32_t>::max()) {
    throw gsp::Error("vertex_triangle_adjacency: too many vertices or faces for libigl.");
  }
  igl::vertex_triangle_adjacency(static_cast<int>(mesh.V.rows), F,
                                 face_adjacency, corner_adjacency);
  out.add_ragged_i32("face", face_adjacency);
  out.add_ragged_i32("corner", corner_adjacency);
}

// Returns face and local-edge indexes across each triangle edge. Replaces IGM_tri_tri_adjacency.
// -1 marks a boundary, a nonmanifold edge, or a repeated edge within one face.
GSP_FUNCTION("igmesh.triangle_adjacency", in, out,
             gsp::input_mesh().triangles().any_value(),
             gsp::output("TT", gsp::i32).cols(3).rows_of("F").index_of("F").or_none(-1),
             gsp::output("TTI", gsp::i32).cols(3).rows_of("F").range(-1, 2)) {
  const Eigen::MatrixXi F = igmesh::faces(gsp::read_mesh(in));
  Eigen::MatrixXi TT = Eigen::MatrixXi::Constant(F.rows(), 3, -1);
  Eigen::MatrixXi TTI = Eigen::MatrixXi::Constant(F.rows(), 3, -1);
  const std::vector<TriangleSide> sides = triangle_edge_sides(F);
  size_t nonmanifold_edges = 0;
  size_t repeated_edges = 0;
  size_t inconsistent_orientation_edges = 0;

  for (size_t begin = 0; begin < sides.size();) {
    size_t end = begin + 1;
    while (end < sides.size() && sides[end].low == sides[begin].low &&
           sides[end].high == sides[begin].high) {
      ++end;
    }

    bool repeated_in_face = false;
    for (size_t side = begin + 1; side < end; ++side) {
      if (sides[side].face == sides[side - 1].face) {
        repeated_in_face = true;
        break;
      }
    }
    if (repeated_in_face) {
      ++repeated_edges;
    }
    if (end - begin > 2) {
      ++nonmanifold_edges;
    } else if (end - begin == 2 && sides[begin].face != sides[begin + 1].face) {
      const TriangleSide& first = sides[begin];
      const TriangleSide& second = sides[begin + 1];
      TT(first.face, first.edge_corner) = second.face;
      TT(second.face, second.edge_corner) = first.face;
      TTI(first.face, first.edge_corner) = second.edge_corner;
      TTI(second.face, second.edge_corner) = first.edge_corner;
      if (first.from == second.from && first.to == second.to) {
        ++inconsistent_orientation_edges;
      }
    }
    begin = end;
  }

  if (nonmanifold_edges > 0) {
    out.warn("triangle_adjacency: " + std::to_string(nonmanifold_edges) +
             (nonmanifold_edges == 1
                  ? " edge has more than two incident triangle sides; TT and TTI use -1 across it."
                  : " edges have more than two incident triangle sides; TT and TTI use -1 across them."));
  }
  if (repeated_edges > 0) {
    out.warn("triangle_adjacency: " + std::to_string(repeated_edges) +
             (repeated_edges == 1
                  ? " edge is repeated within a triangle; TT and TTI use -1 across it."
                  : " edges are repeated within a triangle; TT and TTI use -1 across them."));
  }
  if (inconsistent_orientation_edges > 0) {
    out.warn("triangle_adjacency: " + std::to_string(inconsistent_orientation_edges) +
             (inconsistent_orientation_edges == 1
                  ? " shared edge has inconsistent orientation; both incident triangles direct it the same way."
                  : " shared edges have inconsistent orientation; both incident triangles direct each edge the same way."));
  }
  gsp::add(out, "TT", TT);
  gsp::add(out, "TTI", TTI);
}

// Returns complete simple boundary loops. Replaces IGM_boundary_loop; malformed components are omitted with a warning.
GSP_FUNCTION("igmesh.boundary_loops", in, out,
             gsp::input_mesh().triangles().any_value(),
             gsp::output_ragged("loops").index_of("V")) {
  const gsp::MeshView mesh = gsp::read_mesh(in);
  const Eigen::MatrixXi F = igmesh::faces(mesh);
  size_t omitted_vertex_count = 0;
  const std::vector<std::vector<int32_t>> loops =
      simple_boundary_cycles(F, static_cast<size_t>(mesh.V.rows), omitted_vertex_count);
  if (omitted_vertex_count > 0) {
    const bool singular = omitted_vertex_count == 1;
    out.warn("boundary_loops: " + std::to_string(omitted_vertex_count) +
             (singular
                  ? " boundary vertex belongs to a component that does not form a simple cycle; that component was omitted."
                  : " boundary vertices belong to components that do not form simple cycles; those components were omitted."));
  }
  out.add_ragged_i32("loops", loops);
}

// Returns each edge with one incident triangle, its face row, and its local edge index. Replaces IGM_boundary_facet.
// `local_edge` adds libigl's K index, which v1 did not return. Its range is 0–2.
GSP_FUNCTION("igmesh.boundary_edges", in, out,
             gsp::input_mesh().triangles().any_value(),
             gsp::output("edges", gsp::i32).cols(2).index_of("V"),
             gsp::output("face", gsp::i32).cols(1).rows_of("edges").index_of("F"),
             gsp::output("local_edge", gsp::i32).cols(1).rows_of("edges")
                 .range(0, 2)) {  // Maximum 2 is the third corner of a triangle.
  const Eigen::MatrixXi F = igmesh::faces(gsp::read_mesh(in));
  Eigen::MatrixXi edges;
  Eigen::VectorXi face;
  Eigen::VectorXi local_edge;
  // Libigl expects triangular faces with valid indices and an int face count.
  if (F.rows() > std::numeric_limits<int>::max()) {
    throw gsp::Error("boundary_edges: too many faces for libigl.");
  }
  igl::boundary_facets(F, edges, face, local_edge);
  gsp::add(out, "edges", edges);
  gsp::add(out, "face", face);
  gsp::add(out, "local_edge", local_edge);
}
