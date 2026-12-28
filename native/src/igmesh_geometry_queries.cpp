#include <algorithm>
#include <array>
#include <cmath>
#include <cstdint>
#include <future>
#include <iterator>
#include <limits>
#include <memory>
#include <numeric>
#include <string>
#include <thread>
#include <tuple>
#include <utility>
#include <vector>

#include <Eigen/Core>
#include <Eigen/Sparse>

#include <igl/AABB.h>
#include <igl/barycenter.h>
#include <igl/cotmatrix.h>
#include <igl/fast_winding_number.h>
#include <igl/harmonic.h>
#include <igl/map_vertices_to_circle.h>
#include <igl/min_quad_with_fixed.h>
#include <igl/per_edge_normals.h>
#include <igl/per_face_normals.h>
#include <igl/per_vertex_normals.h>
#include <igl/pseudonormal_test.h>
#include <igl/signed_distance.h>

#include <gsp/cache.h>
#include <gsp/eigen.h>
#include <gsp/gsp.h>

#include "igmesh_common.h"
#include "igmesh_winding_tree.h"

namespace {

using MatrixXd = Eigen::MatrixXd;
using MatrixXi = Eigen::MatrixXi;
using Vec3 = Eigen::Vector3d;
using Row3 = Eigen::RowVector3d;

struct MeshFrame {
  igmesh::GeometryTransform transform;
  MatrixXd V;

  bool initialize(const MatrixXd& source) {
    if (source.rows() == 0 || !source.allFinite()) {
      return false;
    }
    if (transform.normalize(source, V)) {
      return true;
    }

    // A zero extent still has a well-defined translated representation.
    transform.center = source.row(0);
    transform.extent_mantissa = 1.0;
    transform.binary_exponent = 0;
    V = source.rowwise() - transform.center;
    return V.allFinite();
  }

  bool normalize_points(const MatrixXd& source, MatrixXd& result) const {
    result.resize(source.rows(), 3);
    for (Eigen::Index row = 0; row < source.rows(); ++row) {
      for (Eigen::Index axis = 0; axis < 3; ++axis) {
        const double difference = source(row, axis) - transform.center(axis);
        result(row, axis) = std::scalbn(difference, -transform.binary_exponent) /
            transform.extent_mantissa;
      }
    }
    return result.allFinite();
  }

  bool restore_points(const MatrixXd& source, MatrixXd& result) const {
    return transform.restore(source, result);
  }

  double restore_length(double normalized) const {
    return std::scalbn(normalized * transform.extent_mantissa,
                       transform.binary_exponent);
  }
};

MatrixXd undefined_points(Eigen::Index rows) {
  return MatrixXd::Constant(rows, 3, std::numeric_limits<double>::quiet_NaN());
}

struct FastWindingData {
  MeshFrame frame;
  igl::FastWindingNumberBVH bvh;
};

std::shared_ptr<const FastWindingData> fast_winding_data(const gsp::MeshView& mesh) {
  static gsp::Cache<FastWindingData> cache{4};
  const auto key = gsp::CacheKey().add(mesh.V).add(mesh.F);
  return cache.get_or_make(key, [&] {
    auto result = std::make_shared<FastWindingData>();
    const MatrixXd source_V = igmesh::vertices(mesh);
    const MatrixXi F = igmesh::faces(mesh);
    if (!result->frame.initialize(source_V)) {
      throw gsp::Error("fast_winding_number: the mesh has no vertices.");
    }
    if (F.rows() == 0) {
      return result;
    }
    // Libigl requires 3D vertices, triangles, and valid indices. Its BVH initializer
    // indexes the face buffer, so this call is made only when F has at least one row.
    igl::fast_winding_number(result->frame.V, F, 2, result->bvh);
    return result;
  });
}

struct WindingData {
  MeshFrame frame;
  igmesh::WindingTree tree;
};

// This exact winding hierarchy is igMesh code. It welds equal vertices and merges child edge chains.
// This avoids libigl's repeated edge sorts and rand() apex choice.
std::shared_ptr<const WindingData> winding_data(const gsp::MeshView& mesh) {
  static gsp::Cache<WindingData> cache{4};
  const auto key = gsp::CacheKey().add(mesh.V).add(mesh.F);
  return cache.get_or_make(key, [&] {
    auto result = std::make_shared<WindingData>();
    const MatrixXd V = igmesh::vertices(mesh);
    const MatrixXi F = igmesh::faces(mesh);
    if (!result->frame.initialize(V)) {
      throw gsp::Error("signed_distance: the mesh has no finite vertices.");
    }
    if (F.rows() > 0) {
      result->tree.build(result->frame.V, F);
    }
    return result;
  });
}

struct DistanceTree {
  MeshFrame frame;
  MatrixXd V;
  MatrixXd source_V;
  MatrixXi F;
  igl::AABB<MatrixXd, 3> tree;
  igl::AABB<MatrixXd, 3> source_tree;
  bool coordinates_normalized = false;
};

std::shared_ptr<const DistanceTree> distance_tree(const gsp::MeshView& mesh) {
  static gsp::Cache<DistanceTree> cache{4};
  const auto key = gsp::CacheKey().add(mesh.V).add(mesh.F);
  return cache.get_or_make(key, [&] {
    auto result = std::make_shared<DistanceTree>();
    const MatrixXd source_V = igmesh::vertices(mesh);
    result->F = igmesh::faces(mesh);
    if (result->F.rows() == 0) {
      throw gsp::Error("signed_distance: the mesh has no triangles.");
    }
    if (source_V.rows() == 0) {
      throw gsp::Error("signed_distance: the mesh has no vertices.");
    }
    if (result->F.rows() > std::numeric_limits<int>::max()) {
      throw gsp::Error("signed_distance: the mesh has too many triangles for libigl.");
    }
    const double max_abs_coordinate = source_V.cwiseAbs().maxCoeff();
    // Libigl's triangle distance test has fourth-order products at extreme scales.
    if (max_abs_coordinate > 1e75 ||
        (max_abs_coordinate > 0.0 && max_abs_coordinate < 1e-75)) {
      if (!result->frame.initialize(source_V)) {
        throw gsp::Error("signed_distance: the mesh cannot be normalized.");
      }
      result->V = result->frame.V;
      result->source_V = source_V;
      // Keep a source-coordinate tree for queries that cannot be normalized.
      result->source_tree.init(result->source_V, result->F);
      result->coordinates_normalized = true;
    } else {
      result->V = source_V;
    }
    const int face_count = static_cast<int>(result->F.rows());
    MatrixXd barycenters;
    igl::barycenter(result->V, result->F, barycenters);
    MatrixXi sorted_index(result->F.rows(), 3);
    const int bucket_count = std::max(
        1, (std::numeric_limits<int>::max() - face_count) / face_count);
    for (int axis = 0; axis < 3; ++axis) {
      const double minimum = barycenters.col(axis).minCoeff();
      const double maximum = barycenters.col(axis).maxCoeff();
      const double range = maximum - minimum;
      for (int face = 0; face < face_count; ++face) {
        int bucket = 0;
        if (std::isfinite(range) && range > 0.0) {
          const double position =
              (barycenters(face, axis) - minimum) / range;
          bucket = static_cast<int>(std::clamp(
              position * bucket_count, 0.0, static_cast<double>(bucket_count - 1)));
        }
        sorted_index(face, axis) = bucket * face_count + face;
      }
    }
    Eigen::VectorXi face_indices(face_count);
    std::iota(face_indices.begin(), face_indices.end(), 0);
    // These ranks control only the tree split. Each leaf keeps its original triangle.
    result->tree.init(result->V, result->F, sorted_index, face_indices);
    return result;
  });
}

struct Pseudonormals {
  MatrixXd face;
  MatrixXd vertex;
  MatrixXd edge;
  MatrixXi edges;
  Eigen::VectorXi edge_map;
  bool valid = false;
};

std::shared_ptr<const Pseudonormals> pseudonormals(
    const gsp::MeshView& mesh,
    const DistanceTree& tree) {
  static gsp::Cache<Pseudonormals> cache{4};
  const auto key = gsp::CacheKey().add(mesh.V).add(mesh.F);
  return cache.get_or_make(key, [&] {
    auto result = std::make_shared<Pseudonormals>();
    const MatrixXd& V = tree.V;
    const MatrixXi& F = tree.F;
    result->face.resize(F.rows(), 3);
    igl::per_face_normals(V, F, result->face);
    for (Eigen::Index face = 0; face < result->face.rows(); ++face) {
      if (!result->face.row(face).allFinite() ||
          result->face.row(face).squaredNorm() == 0.0) {
        return result;
      }
    }
    igl::per_vertex_normals(
        V, F, igl::PER_VERTEX_NORMALS_WEIGHTING_TYPE_ANGLE, result->face, result->vertex);
    igl::per_edge_normals(
        V, F, igl::PER_EDGE_NORMALS_WEIGHTING_TYPE_UNIFORM, result->face,
        result->edge, result->edges, result->edge_map);
    result->valid = result->vertex.allFinite() && result->edge.allFinite();
    return result;
  });
}

struct DisjointSet {
  std::vector<int32_t> parent;
  std::vector<uint8_t> rank;

  explicit DisjointSet(size_t count) : parent(count), rank(count, 0) {
    std::iota(parent.begin(), parent.end(), int32_t{0});
  }

  int32_t find(int32_t value) {
    int32_t root = value;
    while (parent[static_cast<size_t>(root)] != root) {
      root = parent[static_cast<size_t>(root)];
    }
    while (parent[static_cast<size_t>(value)] != value) {
      const int32_t next = parent[static_cast<size_t>(value)];
      parent[static_cast<size_t>(value)] = root;
      value = next;
    }
    return root;
  }

  void join(int32_t a, int32_t b) {
    const int32_t ra = find(a);
    const int32_t rb = find(b);
    if (ra == rb) {
      return;
    }
    if (rank[static_cast<size_t>(ra)] < rank[static_cast<size_t>(rb)]) {
      parent[static_cast<size_t>(ra)] = rb;
    } else if (rank[static_cast<size_t>(ra)] > rank[static_cast<size_t>(rb)]) {
      parent[static_cast<size_t>(rb)] = ra;
    } else {
      parent[static_cast<size_t>(rb)] = ra;
      ++rank[static_cast<size_t>(ra)];
    }
  }
};

struct MeshComponents {
  std::vector<std::vector<int32_t>> vertices;
  std::vector<std::vector<int32_t>> faces;
  std::vector<int32_t> component_of_vertex;
};

MeshComponents build_mesh_components(const MatrixXi& F, Eigen::Index vertex_count) {
  MeshComponents result;
  DisjointSet sets(static_cast<size_t>(vertex_count));
  for (Eigen::Index face = 0; face < F.rows(); ++face) {
    sets.join(F(face, 0), F(face, 1));
    sets.join(F(face, 1), F(face, 2));
  }

  std::vector<int32_t> component_for_root(static_cast<size_t>(vertex_count), -1);
  result.component_of_vertex.resize(static_cast<size_t>(vertex_count), -1);
  for (int32_t vertex = 0; vertex < vertex_count; ++vertex) {
    const int32_t root = sets.find(vertex);
    int32_t& component = component_for_root[static_cast<size_t>(root)];
    if (component < 0) {
      component = static_cast<int32_t>(result.vertices.size());
      result.vertices.emplace_back();
      result.faces.emplace_back();
    }
    result.component_of_vertex[static_cast<size_t>(vertex)] = component;
    result.vertices[static_cast<size_t>(component)].push_back(vertex);
  }
  for (Eigen::Index face = 0; face < F.rows(); ++face) {
    const int32_t component = result.component_of_vertex[static_cast<size_t>(F(face, 0))];
    result.faces[static_cast<size_t>(component)].push_back(static_cast<int32_t>(face));
  }
  return result;
}

std::shared_ptr<const MeshComponents> mesh_components(const gsp::MeshView& mesh) {
  static gsp::Cache<MeshComponents> cache{4};
  const auto key = gsp::CacheKey()
      .add(mesh.F)
      .add_value(static_cast<uint64_t>(mesh.V.rows));
  return cache.get_or_make(key, [&] {
    return build_mesh_components(
        igmesh::faces(mesh), static_cast<Eigen::Index>(mesh.V.rows));
  });
}

std::shared_ptr<const std::vector<std::vector<int32_t>>> mesh_boundary_loops(
    const gsp::MeshView& mesh,
    const MeshComponents& components) {
  static gsp::Cache<std::vector<std::vector<int32_t>>> cache{4};
  const auto key = gsp::CacheKey()
      .add(mesh.F)
      .add_value(static_cast<uint64_t>(mesh.V.rows));
  return cache.get_or_make(key, [&] {
    auto result = std::make_shared<std::vector<std::vector<int32_t>>>();
    const MatrixXi F = igmesh::faces(mesh);
    const size_t vertex_count = static_cast<size_t>(mesh.V.rows);
    const igmesh::TriangleTopology topology =
        igmesh::analyze_triangle_topology(F, vertex_count, true);

    std::vector<size_t> vertex_face_offsets(vertex_count + 1, 0);
    for (Eigen::Index face = 0; face < F.rows(); ++face) {
      for (int corner = 0; corner < 3; ++corner) {
        ++vertex_face_offsets[static_cast<size_t>(F(face, corner)) + 1];
      }
    }
    for (size_t vertex = 0; vertex < vertex_count; ++vertex) {
      vertex_face_offsets[vertex + 1] += vertex_face_offsets[vertex];
    }
    std::vector<int32_t> vertex_faces(static_cast<size_t>(F.rows()) * 3);
    std::vector<size_t> next_face(vertex_face_offsets.begin(),
                                  vertex_face_offsets.end() - 1);
    for (Eigen::Index face = 0; face < F.rows(); ++face) {
      for (int corner = 0; corner < 3; ++corner) {
        const size_t vertex = static_cast<size_t>(F(face, corner));
        vertex_faces[next_face[vertex]++] = static_cast<int32_t>(face);
      }
    }
    std::vector<uint8_t> unvisited = topology.boundary_vertices;

    for (size_t component = 0; component < components.faces.size(); ++component) {
      const auto& global_faces = components.faces[component];
      if (global_faces.empty()) {
        continue;
      }
      const auto& global_vertices = components.vertices[component];
      bool manifold = true;
      for (const int32_t vertex : global_vertices) {
        if (topology.nonmanifold_edge_vertices[static_cast<size_t>(vertex)] ||
            topology.nonmanifold_link_vertices[static_cast<size_t>(vertex)]) {
          manifold = false;
          break;
        }
      }
      if (!manifold) {
        continue;
      }

      for (const int32_t start : global_vertices) {
        if (!unvisited[static_cast<size_t>(start)]) {
          continue;
        }
        std::vector<int32_t> loop{start};
        unvisited[static_cast<size_t>(start)] = 0;
        while (true) {
          const int32_t vertex = loop.back();
          int32_t next_vertex = -1;
          for (size_t item = vertex_face_offsets[static_cast<size_t>(vertex)];
               item < vertex_face_offsets[static_cast<size_t>(vertex) + 1] &&
                   next_vertex < 0;
               ++item) {
            const int32_t face = vertex_faces[item];
            int corner = -1;
            for (int candidate = 0; candidate < 3; ++candidate) {
              if (F(face, candidate) == vertex) {
                corner = candidate;
              }
            }
            if (corner < 0 ||
                !topology.boundary_face_corners[static_cast<size_t>(face) * 3 + corner]) {
              continue;
            }
            const int32_t candidate = F(face, (corner + 1) % 3);
            if (unvisited[static_cast<size_t>(candidate)]) {
              next_vertex = candidate;
            }
          }
          if (next_vertex < 0) {
            break;
          }
          loop.push_back(next_vertex);
          unvisited[static_cast<size_t>(next_vertex)] = 0;
        }
        result->push_back(std::move(loop));
      }
    }
    return result;
  });
}

struct HarmonicResult {
  MatrixXd UV;
  std::vector<std::string> warnings;
};

struct ScalarComponent {
  std::vector<int32_t> vertices;
  std::vector<int32_t> faces;
  Eigen::SparseMatrix<double> quadratic_form;
  bool has_faces = false;
  bool quadratic_form_finite = true;
};

struct ScalarMeshData {
  std::vector<ScalarComponent> components;
};

struct ScalarSolveComponent {
  std::vector<int32_t> constrained_local;
  igl::min_quad_with_fixed_data<double> factorization;
  bool ready = false;
};

struct ScalarSolveData {
  std::vector<std::shared_ptr<ScalarSolveComponent>> components;
};

std::shared_ptr<const ScalarMeshData> scalar_mesh_data(const gsp::MeshView& mesh) {
  static gsp::Cache<ScalarMeshData> cache{4};
  const auto key = gsp::CacheKey().add(mesh.V).add(mesh.F);
  return cache.get_or_make(key, [&] {
    auto result = std::make_shared<ScalarMeshData>();
    const auto topology = mesh_components(mesh);
    result->components.resize(topology->vertices.size());
    const MatrixXd V = igmesh::vertices(mesh);
    const MatrixXi F = igmesh::faces(mesh);
    if (topology->vertices.size() == 1) {
      ScalarComponent& data = result->components[0];
      data.vertices = topology->vertices[0];
      if (F.rows() > 0) {
        // One connected component uses the original matrices without local copies.
        // The k=1 harmonic solve uses -cotmatrix as its quadratic form.
        igl::cotmatrix(V, F, data.quadratic_form);
        data.has_faces = true;
        for (Eigen::Index i = 0; i < data.quadratic_form.nonZeros(); ++i) {
          data.quadratic_form.valuePtr()[i] = -data.quadratic_form.valuePtr()[i];
          if (!std::isfinite(data.quadratic_form.valuePtr()[i])) {
            data.quadratic_form_finite = false;
            break;
          }
        }
      }
      return result;
    }
    std::vector<int32_t> local_index(static_cast<size_t>(V.rows()), -1);
    for (size_t component = 0; component < topology->vertices.size(); ++component) {
      ScalarComponent& data = result->components[component];
      data.vertices = topology->vertices[component];
      data.faces = topology->faces[component];
      if (data.faces.empty()) {
        continue;
      }
      MatrixXd local_V(static_cast<Eigen::Index>(data.vertices.size()), 3);
      for (size_t local = 0; local < data.vertices.size(); ++local) {
        const int32_t global = data.vertices[local];
        local_index[static_cast<size_t>(global)] = static_cast<int32_t>(local);
        local_V.row(static_cast<Eigen::Index>(local)) = V.row(global);
      }
      MatrixXi local_F(static_cast<Eigen::Index>(data.faces.size()), 3);
      for (size_t local_face = 0; local_face < data.faces.size(); ++local_face) {
        for (int corner = 0; corner < 3; ++corner) {
          local_F(static_cast<Eigen::Index>(local_face), corner) =
              local_index[static_cast<size_t>(F(data.faces[local_face], corner))];
        }
      }
      // cotmatrix needs finite 3D vertices and valid triangle indices. The supported
      // coordinate range keeps its edge products finite, so no coordinate frame is needed.
      // The k=1 harmonic solve uses -cotmatrix as its quadratic form.
      igl::cotmatrix(local_V, local_F, data.quadratic_form);
      data.has_faces = true;
      for (Eigen::Index i = 0; i < data.quadratic_form.nonZeros(); ++i) {
        data.quadratic_form.valuePtr()[i] = -data.quadratic_form.valuePtr()[i];
        if (!std::isfinite(data.quadratic_form.valuePtr()[i])) {
          data.quadratic_form_finite = false;
          break;
        }
      }
    }
    return result;
  });
}

std::shared_ptr<const ScalarSolveData> scalar_solve_data(
    const gsp::MeshView& mesh,
    const ScalarMeshData& mesh_data,
    const std::vector<int32_t>& valid_constraint_vertices) {
  static gsp::Cache<ScalarSolveData> cache{4};
  const gsp::ArrayView<int32_t> fixed{
      valid_constraint_vertices.data(), valid_constraint_vertices.size(), 1};
  const auto key = gsp::CacheKey().add(mesh.V).add(mesh.F).add(fixed);
  return cache.get_or_make(key, [&] {
    auto result = std::make_shared<ScalarSolveData>();
    result->components.resize(mesh_data.components.size());
    std::vector<uint8_t> has_valid_constraint(mesh.V.rows, 0);
    for (const int32_t vertex : valid_constraint_vertices) {
      has_valid_constraint[static_cast<size_t>(vertex)] = 1;
    }
    for (size_t component_index = 0;
         component_index < mesh_data.components.size(); ++component_index) {
      const ScalarComponent& component = mesh_data.components[component_index];
      auto& setup = result->components[component_index];
      setup = std::make_shared<ScalarSolveComponent>();
      for (size_t local = 0; local < component.vertices.size(); ++local) {
        if (has_valid_constraint[static_cast<size_t>(component.vertices[local])]) {
          setup->constrained_local.push_back(static_cast<int32_t>(local));
        }
      }
      if (setup->constrained_local.empty() ||
          setup->constrained_local.size() == component.vertices.size() ||
          !component.has_faces || !component.quadratic_form_finite) {
        continue;
      }

      Eigen::VectorXi b(static_cast<Eigen::Index>(setup->constrained_local.size()));
      for (size_t i = 0; i < setup->constrained_local.size(); ++i) {
        b(static_cast<Eigen::Index>(i)) = setup->constrained_local[i];
      }
      Eigen::SparseMatrix<double> equality(0, component.quadratic_form.rows());
      // libigl's harmonic solve needs a positive-definite fixed-variable system
      // with unique, valid fixed indices. The cache key includes V, F, and them.
      setup->ready = igl::min_quad_with_fixed_precompute(
          component.quadratic_form, b, equality, true, setup->factorization);
    }
    return result;
  });
}

struct EdgeKey {
  int32_t a;
  int32_t b;

  friend bool operator<(const EdgeKey& x, const EdgeKey& y) {
    return std::tie(x.a, x.b) < std::tie(y.a, y.b);
  }
  friend bool operator==(const EdgeKey& x, const EdgeKey& y) {
    return x.a == y.a && x.b == y.b;
  }
};

struct EdgeCrossing {
  EdgeKey key;
  int32_t face;
  int8_t slot;
  Row3 point;
};

struct Segment {
  int32_t a;
  int32_t b;
};

// Not "Polyline": on Windows, wingdi.h declares a global function Polyline, and
// MSVC then reports an ambiguous symbol (error C2872).
struct IsolinePolyline {
  int32_t iso_index;
  std::vector<int32_t> nodes;
  std::vector<Row3> points;
};

EdgeKey crossing_key(int32_t a, int32_t b, double t) {
  if (t == 0.0) {
    return {a, a};
  }
  if (t == 1.0) {
    return {b, b};
  }
  return {std::min(a, b), std::max(a, b)};
}

std::vector<IsolinePolyline> trace_isolines(const MatrixXd& V,
                                     const MatrixXi& F,
                                     const Eigen::Ref<const Eigen::VectorXd>& S,
                                     double iso,
                                     int32_t iso_index,
                                     size_t& equal_level_triangles) {
  std::vector<EdgeCrossing> crossings;
  crossings.reserve(static_cast<size_t>(F.rows()) * 2);
  equal_level_triangles = 0;
  for (Eigen::Index face = 0; face < F.rows(); ++face) {
    if (S(F(face, 0)) == iso && S(F(face, 1)) == iso && S(F(face, 2)) == iso) {
      ++equal_level_triangles;
    }
    for (int edge = 0; edge < 3; ++edge) {
      const int32_t a = F(face, edge);
      const int32_t b = F(face, (edge + 1) % 3);
      const bool a_above = S(a) >= iso;
      const bool b_above = S(b) >= iso;
      if (a_above == b_above) {
        continue;
      }
      const double scale = std::max({std::abs(iso), std::abs(S(a)), std::abs(S(b))});
      const double t = ((iso / scale) - (S(a) / scale)) /
          ((S(b) / scale) - (S(a) / scale));
      Row3 point;
      for (int axis = 0; axis < 3; ++axis) {
        point(axis) = std::lerp(V(a, axis), V(b, axis), t);
      }
      crossings.push_back({crossing_key(a, b, t), static_cast<int32_t>(face),
                           static_cast<int8_t>(edge), point});
    }
  }
  std::sort(crossings.begin(), crossings.end(), [](const EdgeCrossing& a, const EdgeCrossing& b) {
    if (a.key == b.key) {
      return std::tie(a.face, a.slot) < std::tie(b.face, b.slot);
    }
    return a.key < b.key;
  });

  std::vector<Row3> node_positions;
  std::vector<std::array<int32_t, 3>> face_nodes(static_cast<size_t>(F.rows()),
                                                  {-1, -1, -1});
  for (size_t first = 0; first < crossings.size();) {
    size_t last = first + 1;
    while (last < crossings.size() && crossings[last].key == crossings[first].key) {
      ++last;
    }
    const int32_t node = static_cast<int32_t>(node_positions.size());
    node_positions.push_back(crossings[first].point);
    for (size_t i = first; i < last; ++i) {
      face_nodes[static_cast<size_t>(crossings[i].face)][crossings[i].slot] = node;
    }
    first = last;
  }

  std::vector<Segment> segments;
  for (const auto& nodes : face_nodes) {
    std::array<int32_t, 3> crossed{};
    int count = 0;
    for (const int32_t node : nodes) {
      if (node >= 0 && count < 3) {
        crossed[static_cast<size_t>(count++)] = node;
      }
    }
    if (count == 2 && crossed[0] != crossed[1]) {
      segments.push_back({crossed[0], crossed[1]});
    }
  }

  std::vector<std::vector<int32_t>> incident(node_positions.size());
  for (size_t segment = 0; segment < segments.size(); ++segment) {
    incident[static_cast<size_t>(segments[segment].a)].push_back(static_cast<int32_t>(segment));
    incident[static_cast<size_t>(segments[segment].b)].push_back(static_cast<int32_t>(segment));
  }
  std::vector<bool> used(segments.size(), false);
  std::vector<IsolinePolyline> lines;
  auto walk = [&](int32_t start, int32_t first_segment) {
    IsolinePolyline line{iso_index, {start}, {node_positions[static_cast<size_t>(start)]}};
    int32_t current = start;
    int32_t segment = first_segment;
    while (segment >= 0 && !used[static_cast<size_t>(segment)]) {
      used[static_cast<size_t>(segment)] = true;
      const Segment edge = segments[static_cast<size_t>(segment)];
      const int32_t next = edge.a == current ? edge.b : edge.a;
      line.nodes.push_back(next);
      line.points.push_back(node_positions[static_cast<size_t>(next)]);
      if (next == start) {
        break;
      }
      if (incident[static_cast<size_t>(next)].size() != 2) {
        break;
      }
      current = next;
      segment = -1;
      for (const int32_t candidate : incident[static_cast<size_t>(current)]) {
        if (!used[static_cast<size_t>(candidate)]) {
          segment = candidate;
          break;
        }
      }
    }
    return line;
  };
  for (int32_t node = 0; node < static_cast<int32_t>(incident.size()); ++node) {
    if (incident[static_cast<size_t>(node)].size() == 2) {
      continue;
    }
    for (const int32_t segment : incident[static_cast<size_t>(node)]) {
      if (!used[static_cast<size_t>(segment)]) {
        IsolinePolyline line = walk(node, segment);
        if (line.nodes.size() >= 2) {
          lines.push_back(std::move(line));
        }
      }
    }
  }
  for (int32_t segment = 0; segment < static_cast<int32_t>(segments.size()); ++segment) {
    if (!used[static_cast<size_t>(segment)]) {
      IsolinePolyline line = walk(segments[static_cast<size_t>(segment)].a, segment);
      if (line.nodes.size() >= 4 && line.nodes.front() == line.nodes.back()) {
        lines.push_back(std::move(line));
      } else if (line.nodes.size() >= 2) {
        lines.push_back(std::move(line));
      }
    }
  }
  return lines;
}

}

// Computes fast winding numbers at query points. Replaces IGM_fast_winding_number.
// V2 requires triangles and finite coordinates. It returns one value per P and caches the mesh BVH.
// Libigl needs 3D points, valid triangle indices, and nonempty triangles. Empty meshes return zero values.
GSP_FUNCTION("igmesh.fast_winding_number", in, out,
             gsp::input_mesh().triangles(),
             gsp::input_points("P"),
             gsp::output("winding_number", gsp::f64).cols(1).rows_of("P").any_value()) {
  const gsp::MeshView mesh = gsp::read_mesh(in);
  const MatrixXi F = igmesh::faces(mesh);
  const auto P_input = in.f64("P", 3);
  const MatrixXd P = gsp::to_eigen<MatrixXd>(P_input);
  Eigen::VectorXd W = Eigen::VectorXd::Zero(P.rows());
  if (F.rows() > 0 && P.rows() > 0) {
    const auto data = fast_winding_data(mesh);
    MatrixXd normalized_P;
    if (data->frame.normalize_points(P, normalized_P)) {
      // Libigl needs a nonempty triangle list, 3D queries, and valid indices.
      igl::fast_winding_number(data->bvh, 2.0f, normalized_P, W);
    } else {
      for (Eigen::Index row = 0; row < P.rows(); ++row) {
        MatrixXd one = P.row(row);
        MatrixXd normalized_one;
        if (!data->frame.normalize_points(one, normalized_one)) {
          W(row) = 0.0;
          continue;
        }
        Eigen::VectorXd value;
        igl::fast_winding_number(data->bvh, 2.0f, normalized_one, value);
        W(row) = value(0);
      }
    }
  }
  size_t nonfinite = 0;
  for (Eigen::Index row = 0; row < W.rows(); ++row) {
    if (!std::isfinite(W(row))) {
      ++nonfinite;
    }
  }
  if (nonfinite > 0) {
    out.warn("fast_winding_number: " + std::to_string(nonfinite) +
             " winding values are undefined because libigl returned non-finite results.");
  }
  gsp::add(out, "winding_number", W);
}

// The sign of a distance from a winding number w: -1 inside (|w| > 0.5), +1 outside. NaN if w
// is not finite. libigl (and so v1) multiplies the distance by 1 - 2w (types 1 and 2) or
// 1 - 2|w| (type 4). That changes the magnitude wherever w is not exactly 0 or 1: on an open
// mesh, with the single-precision fast winding number, and (types 1 and 2) by a factor of 3
// inside a mesh with reversed faces. Here the magnitude is always the unsigned distance.
static double winding_sign(double winding_number) {
  if (!std::isfinite(winding_number)) {
    return std::numeric_limits<double>::quiet_NaN();
  }
  return std::abs(winding_number) > 0.5 ? -1.0 : 1.0;
}

// Computes signed distances, nearest faces, and closest points. Replaces IGM_signed_distance.
// Types 1 and 2 use the exact igMesh winding hierarchy. libigl's hierarchy builds slowly because
// it sorts each node's edges and uses rand() for fan apexes.
// V2 accepts sign types 0 through 4. Missing sign_type defaults to the v1 value 4.
// It returns NaN for pseudonormal distances on open or nonmanifold meshes.
// For winding types 1, 2, and 4, winding gives only the sign. The magnitude is the unsigned distance.
// It caches search trees. Libigl needs 3D points, nonempty triangles, and valid indices.
GSP_FUNCTION("igmesh.signed_distance", in, out,
             gsp::input_mesh().triangles(),
             gsp::input_points("P"),
             gsp::input_scalar("sign_type", gsp::i32).range(0, 4).optional(), // 4 is the last libigl sign enum.
             gsp::output("distance", gsp::f64).cols(1).rows_of("P").any_value(),
             gsp::output("face", gsp::i32).cols(1).rows_of("P").index_of("F").or_none(-1),
             gsp::output_points("closest_point").rows_of("P").any_value()) {
  const gsp::MeshView mesh = gsp::read_mesh(in);
  const auto P_input = in.f64("P", 3);
  const MatrixXd P = gsp::to_eigen<MatrixXd>(P_input);
  const int sign_type = in.has("sign_type") ? in.scalar<int32_t>("sign_type") : 4;

  static gsp::Cache<igmesh::TriangleTopology> topology_cache{4};
  std::future<std::shared_ptr<const igmesh::TriangleTopology>> topology_future;
  if (sign_type == 0 && P.rows() > 0 && mesh.F.rows > 0) {
    topology_future = std::async(std::launch::async, [mesh] {
      const MatrixXi F = igmesh::faces(mesh);
      const auto key = gsp::CacheKey().add(mesh.F);
      return topology_cache.get_or_make(key, [&] {
        const size_t vertex_count = static_cast<size_t>(F.maxCoeff()) + 1;
        return igmesh::analyze_triangle_topology(F, vertex_count);
      });
    });
  }

  std::future<std::shared_ptr<const WindingData>> winding_future;
  if ((sign_type == 1 || sign_type == 2) && P.rows() > 0 && mesh.F.rows > 0) {
    winding_future = std::async(std::launch::async, [mesh] {
      return winding_data(mesh);
    });
  }

  std::future<std::shared_ptr<const FastWindingData>> fast_future;
  if (sign_type == 4 && P.rows() > 0 && mesh.F.rows > 0) {
    fast_future = std::async(std::launch::async, [mesh] {
      return fast_winding_data(mesh);
    });
  }

  const auto tree_data = distance_tree(mesh);

  Eigen::VectorXd distances = Eigen::VectorXd::Constant(
      P.rows(), std::numeric_limits<double>::quiet_NaN());
  Eigen::VectorXi faces = Eigen::VectorXi::Constant(P.rows(), -1);
  MatrixXd closest = undefined_points(P.rows());

  std::shared_ptr<const Pseudonormals> pseudo;
  if (sign_type == 0 && P.rows() > 0) {
    const auto topology = topology_future.get();
    if (topology->is_closed_oriented_manifold()) {
      pseudo = pseudonormals(mesh, *tree_data);
    }
  }

  std::shared_ptr<const WindingData> winding;
  if (winding_future.valid()) {
    winding = winding_future.get();
  }

  MatrixXd normalized_winding_P;
  bool all_winding_queries_normalized = false;
  if (winding) {
    all_winding_queries_normalized =
        winding->frame.normalize_points(P, normalized_winding_P);
  }

  std::shared_ptr<const FastWindingData> fast;
  MatrixXd normalized_P;
  std::vector<uint8_t> query_normalized(static_cast<size_t>(P.rows()), 1);
  Eigen::VectorXd fast_values = Eigen::VectorXd::Constant(
      P.rows(), std::numeric_limits<double>::quiet_NaN());
  if (sign_type == 4 && P.rows() > 0) {
    fast = fast_future.get();
    fast->frame.normalize_points(P, normalized_P);
    std::vector<Eigen::Index> valid_rows;
    valid_rows.reserve(static_cast<size_t>(P.rows()));
    for (Eigen::Index row = 0; row < P.rows(); ++row) {
      if (normalized_P.row(row).allFinite()) {
        valid_rows.push_back(row);
      } else {
        query_normalized[static_cast<size_t>(row)] = 0;
      }
    }
    if (!valid_rows.empty()) {
      MatrixXd valid_queries(static_cast<Eigen::Index>(valid_rows.size()), 3);
      for (size_t i = 0; i < valid_rows.size(); ++i) {
        valid_queries.row(static_cast<Eigen::Index>(i)) = normalized_P.row(valid_rows[i]);
      }
      Eigen::VectorXd valid_values;
      igl::fast_winding_number(fast->bvh, 2.0f, valid_queries, valid_values);
      for (size_t i = 0; i < valid_rows.size(); ++i) {
        fast_values(valid_rows[i]) = valid_values(static_cast<Eigen::Index>(i));
      }
    }
  }

  MatrixXd normalized_distance_P;
  std::vector<uint8_t> distance_query_normalized;
  if (tree_data->coordinates_normalized) {
    distance_query_normalized.assign(static_cast<size_t>(P.rows()), 0);
    tree_data->frame.normalize_points(P, normalized_distance_P);
    for (Eigen::Index row = 0; row < P.rows(); ++row) {
      if (normalized_distance_P.row(row).allFinite()) {
        distance_query_normalized[static_cast<size_t>(row)] = 1;
      }
    }
  }

  constexpr uint8_t nearest_distance_warning = 1U << 0;
  constexpr uint8_t nearest_face_warning = 1U << 1;
  constexpr uint8_t nearest_closest_warning = 1U << 2;
  constexpr uint8_t pseudonormal_warning = 1U << 3;
  constexpr uint8_t nonfinite_distance_warning = 1U << 4;
  std::vector<uint8_t> row_warnings(static_cast<size_t>(P.rows()), 0);
  const auto process_row = [&](Eigen::Index row) {
    uint8_t warnings = 0;
    Row3 query = P.row(row);
    bool use_normalized_coordinates = false;
    if (tree_data->coordinates_normalized) {
      if (distance_query_normalized[static_cast<size_t>(row)]) {
        query = normalized_distance_P.row(row);
        use_normalized_coordinates = true;
      } else if (sign_type == 0) {
        warnings = static_cast<uint8_t>(warnings | nearest_distance_warning);
        warnings = static_cast<uint8_t>(warnings | nearest_face_warning);
        warnings = static_cast<uint8_t>(warnings | nearest_closest_warning);
        row_warnings[static_cast<size_t>(row)] = warnings;
        return;
      }
    }
    const MatrixXd& distance_vertices =
        tree_data->coordinates_normalized && !use_normalized_coordinates
            ? tree_data->source_V
            : tree_data->V;
    const igl::AABB<MatrixXd, 3>& distance_hierarchy =
        tree_data->coordinates_normalized && !use_normalized_coordinates
            ? tree_data->source_tree
            : tree_data->tree;
    Row3 closest_local;
    int face = -1;
    const double squared = distance_hierarchy.squared_distance(
        distance_vertices, tree_data->F, query, face, closest_local);
    const bool face_found = face >= 0 && face < tree_data->F.rows();
    if (face_found) {
      faces(row) = face;
    } else {
      warnings = static_cast<uint8_t>(warnings | nearest_face_warning);
    }
    if (!face_found || !std::isfinite(squared) || squared < 0.0 || !closest_local.allFinite()) {
      warnings = static_cast<uint8_t>(warnings | nearest_distance_warning);
      warnings = static_cast<uint8_t>(warnings | nearest_closest_warning);
      row_warnings[static_cast<size_t>(row)] = warnings;
      return;
    }
    Row3 closest_output = closest_local;
    if (use_normalized_coordinates) {
      for (Eigen::Index axis = 0; axis < 3; ++axis) {
        closest_output(axis) = tree_data->frame.restore_length(closest_local(axis)) +
            tree_data->frame.transform.center(axis);
      }
    }
    if (!closest_output.allFinite()) {
      warnings = static_cast<uint8_t>(warnings | nearest_distance_warning);
      warnings = static_cast<uint8_t>(warnings | nearest_closest_warning);
      row_warnings[static_cast<size_t>(row)] = warnings;
      return;
    }
    closest.row(row) = closest_output;

    const double normalized_magnitude = std::sqrt(squared);
    const double magnitude = use_normalized_coordinates
        ? tree_data->frame.restore_length(normalized_magnitude)
        : normalized_magnitude;
    double sign = 1.0;
    if (sign_type == 0) {
      if (!pseudo || !pseudo->valid) {
        warnings = static_cast<uint8_t>(warnings | pseudonormal_warning);
        row_warnings[static_cast<size_t>(row)] = warnings;
        return;
      }
      Row3 pseudo_closest = closest_local;
      Row3 normal;
      // The closest feature, face map, and unit normals satisfy pseudonormal_test's inputs.
      igl::pseudonormal_test(tree_data->V, tree_data->F,
                             pseudo->face, pseudo->vertex, pseudo->edge,
                             pseudo->edge_map, query, face, pseudo_closest, sign, normal);
      if (!std::isfinite(sign) || !normal.allFinite()) {
        warnings = static_cast<uint8_t>(warnings | pseudonormal_warning);
        row_warnings[static_cast<size_t>(row)] = warnings;
        return;
      }
    } else if ((sign_type == 1 || sign_type == 2) &&
               (all_winding_queries_normalized ||
                normalized_winding_P.row(row).allFinite())) {
      const Vec3 normalized_query = normalized_winding_P.row(row).transpose();
      sign = winding_sign(winding->tree.winding_number(normalized_query));
    } else if (sign_type == 4 && query_normalized[static_cast<size_t>(row)]) {
      sign = winding_sign(fast_values(row));
    }
    distances(row) = sign * magnitude;
    if (!std::isfinite(distances(row))) {
      distances(row) = std::numeric_limits<double>::quiet_NaN();
      warnings = static_cast<uint8_t>(warnings | nonfinite_distance_warning);
    }
    row_warnings[static_cast<size_t>(row)] = warnings;
  };

  constexpr Eigen::Index parallel_minimum_rows = 512;
  const std::size_t row_count = static_cast<std::size_t>(P.rows());
  const unsigned int available_threads = std::thread::hardware_concurrency();
  const std::size_t worker_count = std::min(
      static_cast<std::size_t>(available_threads), row_count);
  if (P.rows() >= parallel_minimum_rows && worker_count > 1) {
    std::vector<std::jthread> workers;
    workers.reserve(worker_count);
    const std::size_t rows_per_worker = row_count / worker_count;
    const std::size_t extra_rows = row_count % worker_count;
    for (std::size_t worker = 0; worker < worker_count; ++worker) {
      const std::size_t begin = worker * rows_per_worker +
          std::min(worker, extra_rows);
      const std::size_t end = begin + rows_per_worker +
          static_cast<std::size_t>(worker < extra_rows);
      workers.emplace_back([&process_row, begin, end] {
        for (std::size_t row = begin; row < end; ++row) {
          process_row(static_cast<Eigen::Index>(row));
        }
      });
    }
    for (std::jthread& worker : workers) {
      worker.join();
    }
  } else {
    for (Eigen::Index row = 0; row < P.rows(); ++row) {
      process_row(row);
    }
  }

  size_t undefined_pseudonormal = 0;
  size_t undefined_nearest_distance = 0;
  size_t undefined_nearest_closest = 0;
  size_t undefined_nearest_face = 0;
  size_t undefined_distance_nonfinite = 0;
  for (uint8_t warnings : row_warnings) {
    undefined_nearest_distance +=
        (warnings & nearest_distance_warning) != 0 ? 1U : 0U;
    undefined_nearest_face += (warnings & nearest_face_warning) != 0 ? 1U : 0U;
    undefined_nearest_closest +=
        (warnings & nearest_closest_warning) != 0 ? 1U : 0U;
    undefined_pseudonormal += (warnings & pseudonormal_warning) != 0 ? 1U : 0U;
    undefined_distance_nonfinite +=
        (warnings & nonfinite_distance_warning) != 0 ? 1U : 0U;
  }
  if (undefined_nearest_distance > 0) {
    out.warn("signed_distance: " + std::to_string(undefined_nearest_distance) +
             " distance values are undefined because the nearest-point result was non-finite.");
  }
  if (undefined_nearest_face > 0) {
    const bool singular = undefined_nearest_face == 1;
    out.warn("signed_distance: " + std::to_string(undefined_nearest_face) +
             (singular ? " face index is" : " face indices are") +
             " undefined because the nearest-point search returned no face.");
  }
  if (undefined_nearest_closest > 0) {
    out.warn("signed_distance: " + std::to_string(undefined_nearest_closest) +
             " closest points are undefined because the nearest-point result was non-finite.");
  }
  if (undefined_pseudonormal > 0) {
    out.warn("signed_distance: " + std::to_string(undefined_pseudonormal) +
             " signed distance values are undefined because pseudonormal sign requires a closed, consistently oriented manifold.");
  }
  if (undefined_distance_nonfinite > 0) {
    out.warn("signed_distance: " + std::to_string(undefined_distance_nonfinite) +
             " distance values are undefined because the signed distance was non-finite.");
  }
  gsp::add(out, "distance", distances);
  gsp::add(out, "face", faces);
  gsp::add(out, "closest_point", closest);
}

// Maps the longest boundary loop to a unit circle and solves a k-harmonic map. Replaces IGM_param_harmonic.
// V2 accepts k=1 or k=2. It uses the loop's component and returns UV points with z=0.
// Missing k defaults to 1, as in v1.
// It marks vertices outside that component as NaN. It caches results by V, F, and k.
// Libigl needs a manifold triangle component and a nonempty boundary loop with positive perimeter.
GSP_FUNCTION("igmesh.harmonic_parametrization", in, out,
             gsp::input_mesh().triangles(),
             gsp::input_scalar("k", gsp::i32).range(1, 2).optional(), // libigl states k > 2 is not robust.
             gsp::output_points("UV").rows_of("V").any_value()) {
  const gsp::MeshView mesh = gsp::read_mesh(in);
  const int order = in.has("k") ? in.scalar<int32_t>("k") : 1;
  static gsp::Cache<HarmonicResult> cache{4};
  const auto key = gsp::CacheKey().add(mesh.V).add(mesh.F)
      .add_value(static_cast<uint64_t>(order));
  const auto result = cache.get_or_make(key, [&] {
    auto result = std::make_shared<HarmonicResult>();
    const auto topology = mesh_components(mesh);
    const auto boundary_loops = mesh_boundary_loops(mesh, *topology);
    if (boundary_loops->empty()) {
      throw gsp::Error("harmonic_parametrization: the mesh has no valid boundary loop.");
    }
    size_t selected = 0;
    for (size_t loop = 1; loop < boundary_loops->size(); ++loop) {
      if ((*boundary_loops)[loop].size() > (*boundary_loops)[selected].size()) {
        selected = loop;
      }
    }

    const MatrixXd V = igmesh::vertices(mesh);
    const MatrixXi F = igmesh::faces(mesh);
    const std::vector<int32_t>& boundary_global = (*boundary_loops)[selected];
    const int32_t component = topology->component_of_vertex[static_cast<size_t>(boundary_global[0])];
    const std::vector<int32_t>& global_vertices =
        topology->vertices[static_cast<size_t>(component)];
    const std::vector<int32_t>& global_faces = topology->faces[static_cast<size_t>(component)];

    const bool use_global_mesh =
        global_vertices.size() == static_cast<size_t>(V.rows()) &&
        global_faces.size() == static_cast<size_t>(F.rows());
    MatrixXd local_V;
    MatrixXi local_F;
    Eigen::VectorXi boundary(static_cast<Eigen::Index>(boundary_global.size()));
    if (use_global_mesh) {
      for (size_t index = 0; index < boundary_global.size(); ++index) {
        boundary(static_cast<Eigen::Index>(index)) = boundary_global[index];
      }
    } else {
      std::vector<int32_t> local_index(static_cast<size_t>(V.rows()), -1);
      local_V.resize(static_cast<Eigen::Index>(global_vertices.size()), 3);
      for (size_t local = 0; local < global_vertices.size(); ++local) {
        const int32_t global = global_vertices[local];
        local_index[static_cast<size_t>(global)] = static_cast<int32_t>(local);
        local_V.row(static_cast<Eigen::Index>(local)) = V.row(global);
      }
      local_F.resize(static_cast<Eigen::Index>(global_faces.size()), 3);
      for (size_t local_face = 0; local_face < global_faces.size(); ++local_face) {
        for (int corner = 0; corner < 3; ++corner) {
          local_F(static_cast<Eigen::Index>(local_face), corner) =
              local_index[static_cast<size_t>(F(global_faces[local_face], corner))];
        }
      }
      for (size_t index = 0; index < boundary_global.size(); ++index) {
        boundary(static_cast<Eigen::Index>(index)) =
            local_index[static_cast<size_t>(boundary_global[index])];
      }
    }
    MatrixXd boundary_uv;
    // map_vertices_to_circle divides by perimeter, so a loop with zero length is rejected here.
    double perimeter = 0.0;
    for (size_t index = 0; index < boundary_global.size(); ++index) {
      const int32_t a = boundary_global[index];
      const int32_t b = boundary_global[(index + 1) % boundary_global.size()];
      perimeter += (V.row(a) - V.row(b)).norm();
    }
    if (boundary.size() < 3 || !std::isfinite(perimeter) || perimeter == 0.0) {
      throw gsp::Error("harmonic_parametrization: the longest boundary loop has zero perimeter.");
    }
    igl::map_vertices_to_circle(V, Eigen::Map<const Eigen::VectorXi>(
        boundary_global.data(), static_cast<Eigen::Index>(boundary_global.size())), boundary_uv);

    MatrixXd local_uv;
    const MatrixXd& solve_V = use_global_mesh ? V : local_V;
    const MatrixXi& solve_F = use_global_mesh ? F : local_F;
    // libigl's solve needs one unknown or more: min_quad_with_fixed_precompute has an assertion
    // for a system without unknowns, and a Release build does not check it. If each vertex of
    // the component is on the selected loop, the circle positions of the loop are the map.
    std::vector<char> on_loop(static_cast<size_t>(V.rows()), 0);
    size_t loop_vertices = 0;
    for (const int32_t vertex : boundary_global) {
      if (on_loop[static_cast<size_t>(vertex)] == 0) {
        on_loop[static_cast<size_t>(vertex)] = 1;
        ++loop_vertices;
      }
    }
    const bool has_unknown = loop_vertices < global_vertices.size();
    const bool solved = has_unknown && igl::harmonic(
        solve_V, solve_F, boundary, boundary_uv, order, local_uv) &&
        local_uv.rows() == solve_V.rows() && local_uv.cols() == 2 && local_uv.allFinite();
    MatrixXd UV = undefined_points(V.rows());
    size_t undefined_component_values = 0;
    if (solved) {
      for (size_t local = 0; local < global_vertices.size(); ++local) {
        const int32_t global = global_vertices[local];
        UV(global, 0) = local_uv(static_cast<Eigen::Index>(local), 0);
        UV(global, 1) = local_uv(static_cast<Eigen::Index>(local), 1);
        UV(global, 2) = 0.0;
      }
    } else {
      for (size_t local = 0; local < boundary_global.size(); ++local) {
        const int32_t global = boundary_global[local];
        UV(global, 0) = boundary_uv(static_cast<Eigen::Index>(local), 0);
        UV(global, 1) = boundary_uv(static_cast<Eigen::Index>(local), 1);
        UV(global, 2) = 0.0;
      }
      // Without an unknown, each vertex of the component is on the loop and has its value.
      undefined_component_values = global_vertices.size() - loop_vertices;
    }
    size_t outside_component_values = 0;
    for (Eigen::Index vertex = 0; vertex < V.rows(); ++vertex) {
      if (topology->component_of_vertex[static_cast<size_t>(vertex)] != component) {
        ++outside_component_values;
      }
    }
    if (outside_component_values > 0) {
      result->warnings.emplace_back("harmonic_parametrization: " + std::to_string(outside_component_values) +
               " UV rows are undefined for vertices outside the longest boundary loop's component.");
    }
    if (boundary_loops->size() > 1) {
      result->warnings.emplace_back("harmonic_parametrization: " +
               std::to_string(boundary_loops->size() - 1) +
               " other boundary loops were not mapped to the circle.");
    }
    if (undefined_component_values > 0) {
      result->warnings.emplace_back("harmonic_parametrization: " + std::to_string(undefined_component_values) +
               " UV rows are undefined because libigl's harmonic solve failed.");
    }
    result->UV = std::move(UV);
    return result;
  });
  for (const std::string& warning : result->warnings) {
    out.warn(warning);
  }
  gsp::add(out, "UV", result->UV);
}

// Interpolates constraints with the cotangent Laplacian. Replaces IGM_laplacian_scalar and IGM_constrained_scalar.
// V2 combines both exports. It collapses equal duplicates and marks conflicting vertices as NaN.
// It marks unanchored components as NaN. It caches cotangent matrices and fixed-system factorizations.
// Libigl needs valid triangle indices, unique fixed vertices, finite coordinates, and a solvable system.
GSP_FUNCTION("igmesh.constrained_scalar", in, out,
             gsp::input_mesh().triangles(),
             gsp::input("indices", gsp::i32).cols(1).index_of("V"),
             gsp::input("values", gsp::f64).cols(1).rows_of("indices"),
             gsp::output("S", gsp::f64).cols(1).rows_of("V").any_value()) {
  const gsp::MeshView mesh = gsp::read_mesh(in);
  const auto indices = in.i32("indices", 1);
  const auto values = in.f64("values", 1);
  const auto data = scalar_mesh_data(mesh);
  const double nan = std::numeric_limits<double>::quiet_NaN();
  Eigen::VectorXd result = Eigen::VectorXd::Constant(
      static_cast<Eigen::Index>(mesh.V.rows), nan);
  std::vector<double> constraint_value(mesh.V.rows, nan);
  std::vector<bool> has_constraint(mesh.V.rows, false);
  std::vector<bool> conflict(mesh.V.rows, false);
  std::vector<int32_t> constrained_vertex_candidates;
  size_t conflicting_vertices = 0;
  for (size_t i = 0; i < indices.rows; ++i) {
    const size_t vertex = static_cast<size_t>(indices.data[i]);
    const double value = values.data[i];
    if (!has_constraint[vertex]) {
      has_constraint[vertex] = true;
      constraint_value[vertex] = value;
      constrained_vertex_candidates.push_back(static_cast<int32_t>(vertex));
    } else if (constraint_value[vertex] != value && !conflict[vertex]) {
      conflict[vertex] = true;
      ++conflicting_vertices;
    }
  }

  std::sort(constrained_vertex_candidates.begin(), constrained_vertex_candidates.end());
  std::vector<int32_t> valid_constraint_vertices;
  valid_constraint_vertices.reserve(constrained_vertex_candidates.size());
  for (const int32_t vertex : constrained_vertex_candidates) {
    if (!conflict[static_cast<size_t>(vertex)]) {
      valid_constraint_vertices.push_back(vertex);
    }
  }
  const auto solve_data = scalar_solve_data(mesh, *data, valid_constraint_vertices);

  size_t unconstrained_values = 0;
  size_t failed_values = 0;
  for (size_t component_index = 0; component_index < data->components.size();
       ++component_index) {
    const ScalarComponent& component = data->components[component_index];
    const ScalarSolveComponent& setup = *solve_data->components[component_index];
    if (setup.constrained_local.empty()) {
      for (const int32_t global : component.vertices) {
        if (!conflict[static_cast<size_t>(global)]) {
          ++unconstrained_values;
        }
      }
      continue;
    }
    if (setup.constrained_local.size() == component.vertices.size()) {
      for (size_t local = 0; local < component.vertices.size(); ++local) {
        const int32_t global = component.vertices[local];
        if (!conflict[static_cast<size_t>(global)]) {
          result(global) = constraint_value[static_cast<size_t>(global)];
        }
      }
      continue;
    }
    if (!setup.ready) {
      for (const int32_t global : component.vertices) {
        if (has_constraint[static_cast<size_t>(global)] &&
            !conflict[static_cast<size_t>(global)]) {
          result(global) = constraint_value[static_cast<size_t>(global)];
        } else if (!conflict[static_cast<size_t>(global)]) {
          ++failed_values;
        }
      }
      continue;
    }

    Eigen::MatrixXd bc(static_cast<Eigen::Index>(setup.constrained_local.size()), 1);
    for (size_t i = 0; i < setup.constrained_local.size(); ++i) {
      const int32_t global = component.vertices[static_cast<size_t>(setup.constrained_local[i])];
      bc(static_cast<Eigen::Index>(i), 0) = constraint_value[static_cast<size_t>(global)];
    }
    Eigen::VectorXd local_result;
    const Eigen::VectorXd B = Eigen::VectorXd::Zero(
        static_cast<Eigen::Index>(component.vertices.size()));
    const Eigen::VectorXd Beq;
    const bool solved = igl::min_quad_with_fixed_solve(
        setup.factorization, B, bc, Beq, local_result) &&
        local_result.size() == static_cast<Eigen::Index>(component.vertices.size()) &&
        local_result.allFinite();
    if (!solved) {
      for (const int32_t global : component.vertices) {
        if (has_constraint[static_cast<size_t>(global)] &&
            !conflict[static_cast<size_t>(global)]) {
          result(global) = constraint_value[static_cast<size_t>(global)];
        } else if (!conflict[static_cast<size_t>(global)]) {
          ++failed_values;
        }
      }
      continue;
    }
    for (size_t local = 0; local < component.vertices.size(); ++local) {
      const int32_t global = component.vertices[local];
      if (!conflict[static_cast<size_t>(global)]) {
        result(global) = local_result(static_cast<Eigen::Index>(local));
      }
    }
  }
  if (conflicting_vertices > 0) {
    out.warn("constrained_scalar: " + std::to_string(conflicting_vertices) +
             " scalar values are undefined because a vertex has conflicting duplicate constraints.");
  }
  if (unconstrained_values > 0) {
    out.warn("constrained_scalar: " + std::to_string(unconstrained_values) +
             " scalar values are undefined because their connected component has no valid constraint.");
  }
  if (failed_values > 0) {
    out.warn("constrained_scalar: " + std::to_string(failed_values) +
             " scalar values are undefined because libigl's cotangent solve failed.");
  }
  gsp::add(out, "S", result);
}

// Extracts ordered isolines from a per-vertex scalar field. Replaces IGM_extract_isoline_polylines.
// V2 takes absolute iso values and returns point-to-polyline and point-to-iso indices.
// It keeps the repeated first point of each closed line. It does not call libigl.
// The mesh needs triangles. Coordinates, scalar values, and iso values must be finite.
GSP_FUNCTION("igmesh.isolines", in, out,
             gsp::input_mesh().triangles(),
             gsp::input("S", gsp::f64).cols(1).rows_of("V"),
             gsp::input("iso_values", gsp::f64).cols(1),
             gsp::output_points("P"),
             gsp::output("polyline", gsp::i32).cols(1).rows_of("P").index_of("polyline_iso"),
             gsp::output("iso_index", gsp::i32).cols(1).rows_of("P").index_of("iso_values"),
             gsp::output("polyline_iso", gsp::i32).cols(1).index_of("iso_values")) {
  const gsp::MeshView mesh = gsp::read_mesh(in);
  const MatrixXd V = igmesh::vertices(mesh);
  const MatrixXi F = igmesh::faces(mesh);
  const auto scalar_input = in.f64("S", 1);
  const Eigen::VectorXd S = gsp::to_eigen<Eigen::VectorXd>(scalar_input);
  const auto iso_input = in.f64("iso_values", 1);
  std::vector<IsolinePolyline> lines;
  for (size_t iso_index = 0; iso_index < iso_input.rows; ++iso_index) {
    size_t equal_level_triangles = 0;
    std::vector<IsolinePolyline> at_iso = trace_isolines(
        V, F, S, iso_input.data[iso_index], static_cast<int32_t>(iso_index),
        equal_level_triangles);
    lines.insert(lines.end(), std::make_move_iterator(at_iso.begin()),
                 std::make_move_iterator(at_iso.end()));
    if (equal_level_triangles > 0) {
      const bool singular = equal_level_triangles == 1;
      out.warn("isolines: " + std::to_string(equal_level_triangles) +
               (singular ? " triangle has" : " triangles have") +
               " all three scalar values equal to iso_values[" +
               std::to_string(iso_index) + "]" +
               (singular ? "; no line is defined for that triangle."
                         : "; no line is defined for those triangles."));
    }
  }

  size_t point_count = 0;
  for (const IsolinePolyline& line : lines) {
    if (line.nodes.size() > std::numeric_limits<size_t>::max() - point_count) {
      throw gsp::Error("isolines: too many output points.");
    }
    point_count += line.nodes.size();
  }
  MatrixXd P(static_cast<Eigen::Index>(point_count), 3);
  Eigen::VectorXi polyline(static_cast<Eigen::Index>(point_count));
  Eigen::VectorXi iso_index(static_cast<Eigen::Index>(point_count));
  Eigen::VectorXi polyline_iso(static_cast<Eigen::Index>(lines.size()));
  size_t offset = 0;
  for (size_t line_index = 0; line_index < lines.size(); ++line_index) {
    const IsolinePolyline& line = lines[line_index];
    polyline_iso(static_cast<Eigen::Index>(line_index)) = line.iso_index;
    for (size_t point = 0; point < line.points.size(); ++point) {
      P.row(static_cast<Eigen::Index>(offset)) = line.points[point];
      polyline(static_cast<Eigen::Index>(offset)) = static_cast<int32_t>(line_index);
      iso_index(static_cast<Eigen::Index>(offset)) = line.iso_index;
      ++offset;
    }
  }
  gsp::add(out, "P", P);
  gsp::add(out, "polyline", polyline);
  gsp::add(out, "iso_index", iso_index);
  gsp::add(out, "polyline_iso", polyline_iso);
}
