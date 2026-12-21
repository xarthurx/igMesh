#include <algorithm>
#include <array>
#include <cmath>
#include <cstdint>
#include <limits>
#include <memory>
#include <string>
#include <unordered_set>
#include <vector>

#include <igl/avg_edge_length.h>
#include <igl/heat_geodesics.h>

#include <gsp/cache.h>
#include <gsp/eigen.h>
#include <gsp/gsp.h>

#include "igmesh_common.h"

namespace {

using HeatData = igl::HeatGeodesicsData<double>;
using Face = std::array<int32_t, 3>;

class DisjointSet {
 public:
  explicit DisjointSet(size_t count) : parent_(count) {
    for (size_t i = 0; i < count; ++i) {
      parent_[i] = i;
    }
  }

  size_t find(size_t value) {
    size_t root = value;
    while (parent_[root] != root) {
      root = parent_[root];
    }
    while (parent_[value] != value) {
      const size_t next = parent_[value];
      parent_[value] = root;
      value = next;
    }
    return root;
  }

  void join(size_t a, size_t b) {
    a = find(a);
    b = find(b);
    if (a != b) {
      parent_[b] = a;
    }
  }

 private:
  std::vector<size_t> parent_;
};

enum class FaceArea { positive, zero, nonfinite };

FaceArea face_area_kind(const Eigen::MatrixXd& V, const Face& face) {
  const Eigen::RowVector3d a = V.row(face[0]);
  const Eigen::RowVector3d b = V.row(face[1]);
  const Eigen::RowVector3d c = V.row(face[2]);
  if (!a.allFinite() || !b.allFinite() || !c.allFinite()) {
    return FaceArea::nonfinite;
  }

  const auto classify_edges = [](const Eigen::Vector3d& ab,
                                 const Eigen::Vector3d& ac) {
    const double scale = std::max(ab.cwiseAbs().maxCoeff(), ac.cwiseAbs().maxCoeff());
    if (scale == 0.0) {
      return FaceArea::zero;
    }
    const Eigen::Vector3d cross = (ab / scale).cross(ac / scale);
    if (!cross.allFinite()) {
      return FaceArea::nonfinite;
    }
    return cross.isZero(0.0) ? FaceArea::zero : FaceArea::positive;
  };

  const Eigen::Vector3d ab = (b - a).transpose();
  const Eigen::Vector3d ac = (c - a).transpose();
  if (ab.allFinite() && ac.allFinite()) {
    return classify_edges(ab, ac);
  }

  Eigen::MatrixXd face_vertices(3, 3);
  face_vertices.row(0) = a;
  face_vertices.row(1) = b;
  face_vertices.row(2) = c;
  Eigen::MatrixXd normalized_vertices;
  igmesh::GeometryTransform transform;
  if (!transform.normalize(face_vertices, normalized_vertices)) {
    return FaceArea::nonfinite;
  }
  const Eigen::Vector3d normalized_ab =
      (normalized_vertices.row(1) - normalized_vertices.row(0)).transpose();
  const Eigen::Vector3d normalized_ac =
      (normalized_vertices.row(2) - normalized_vertices.row(0)).transpose();
  if (!normalized_ab.allFinite() || !normalized_ac.allFinite()) {
    return FaceArea::nonfinite;
  }
  return classify_edges(normalized_ab, normalized_ac);
}

struct HeatComponent {
  std::vector<int32_t> vertices;
  std::unique_ptr<HeatData> data;
  igmesh::GeometryTransform transform;
  enum class Status { failed, no_interior_vertex, ready } status = Status::failed;
  std::string error;
};

struct PreparedHeat {
  std::vector<HeatComponent> components;
  std::vector<int32_t> component_for_vertex;
  std::vector<int32_t> local_for_vertex;
  std::vector<std::string> warnings;
};

bool has_interior_vertex(const Eigen::MatrixXi& faces, size_t vertex_count) {
  std::vector<std::pair<int32_t, int32_t>> edges;
  edges.reserve(static_cast<size_t>(faces.rows()) * 3);
  for (Eigen::Index face = 0; face < faces.rows(); ++face) {
    for (Eigen::Index corner = 0; corner < 3; ++corner) {
      const int32_t a = faces(face, corner);
      const int32_t b = faces(face, (corner + 1) % 3);
      edges.emplace_back(std::min(a, b), std::max(a, b));
    }
  }
  std::sort(edges.begin(), edges.end());

  std::vector<bool> non_interior_vertex(vertex_count, false);
  for (size_t begin = 0; begin < edges.size();) {
    size_t end = begin + 1;
    while (end < edges.size() && edges[end] == edges[begin]) {
      ++end;
    }
    if (end - begin != 2) {
      non_interior_vertex[static_cast<size_t>(edges[begin].first)] = true;
      non_interior_vertex[static_cast<size_t>(edges[begin].second)] = true;
    }
    begin = end;
  }
  return std::find(non_interior_vertex.begin(), non_interior_vertex.end(), false) !=
         non_interior_vertex.end();
}

PreparedHeat prepare_heat(const gsp::MeshView& mesh) {
  if (mesh.V.rows > static_cast<size_t>(std::numeric_limits<int>::max()) ||
      mesh.F.rows > static_cast<size_t>(std::numeric_limits<int>::max() / 3)) {
    throw gsp::Error("mesh is too large for libigl heat geodesics");
  }

  const Eigen::MatrixXd V = igmesh::vertices(mesh);
  const Eigen::MatrixXi F = igmesh::faces(mesh);
  const size_t vertex_count = static_cast<size_t>(V.rows());
  PreparedHeat prepared;
  prepared.component_for_vertex.assign(vertex_count, -1);
  prepared.local_for_vertex.assign(vertex_count, -1);

  std::vector<Face> faces;
  faces.reserve(static_cast<size_t>(F.rows()));
  std::vector<bool> used(vertex_count, false);
  size_t zero_area_faces = 0;
  size_t nonfinite_area_faces = 0;
  for (Eigen::Index f = 0; f < F.rows(); ++f) {
    const Face face{F(f, 0), F(f, 1), F(f, 2)};
    const FaceArea area = face_area_kind(V, face);
    if (area == FaceArea::zero) {
      ++zero_area_faces;
      continue;
    }
    if (area == FaceArea::nonfinite) {
      ++nonfinite_area_faces;
      continue;
    }
    faces.push_back(face);
    for (const int32_t vertex : face) {
      used[static_cast<size_t>(vertex)] = true;
    }
  }

  if (faces.empty()) {
    throw gsp::Error("mesh has no positive-area faces for heat geodesics");
  }
  if (zero_area_faces > 0) {
    if (zero_area_faces == 1) {
      prepared.warnings.push_back("heat_geodesic: 1 zero-area face was skipped.");
    } else {
      prepared.warnings.push_back("heat_geodesic: " + std::to_string(zero_area_faces) +
                                  " zero-area faces were skipped.");
    }
  }
  if (nonfinite_area_faces > 0) {
    if (nonfinite_area_faces == 1) {
      prepared.warnings.push_back("heat_geodesic: 1 face with nonfinite area was skipped.");
    } else {
      prepared.warnings.push_back("heat_geodesic: " + std::to_string(nonfinite_area_faces) +
                                  " faces with nonfinite area were skipped.");
    }
  }

  const size_t unused_count = static_cast<size_t>(
      std::count(used.begin(), used.end(), false));
  if (unused_count > 0) {
    prepared.warnings.push_back("heat_geodesic: " + std::to_string(unused_count) +
                                " vertices have no incident positive-area face; their distances are NaN.");
  }

  DisjointSet sets(vertex_count);
  for (const Face& face : faces) {
    sets.join(static_cast<size_t>(face[0]), static_cast<size_t>(face[1]));
    sets.join(static_cast<size_t>(face[1]), static_cast<size_t>(face[2]));
  }

  std::vector<int32_t> component_for_root(vertex_count, -1);
  std::vector<std::vector<int32_t>> component_vertices;
  for (size_t vertex = 0; vertex < vertex_count; ++vertex) {
    if (!used[vertex]) {
      continue;
    }
    const size_t root = sets.find(vertex);
    int32_t& component = component_for_root[root];
    if (component < 0) {
      component = static_cast<int32_t>(component_vertices.size());
      component_vertices.emplace_back();
    }
    prepared.component_for_vertex[vertex] = component;
    component_vertices[static_cast<size_t>(component)].push_back(
        static_cast<int32_t>(vertex));
  }

  std::vector<std::vector<Face>> component_faces(component_vertices.size());
  for (const Face& face : faces) {
    const int32_t component =
        prepared.component_for_vertex[static_cast<size_t>(face[0])];
    component_faces[static_cast<size_t>(component)].push_back(face);
  }

  prepared.components.resize(component_vertices.size());
  std::vector<int32_t> local_index(vertex_count, -1);
  for (size_t component_index = 0; component_index < component_vertices.size();
       ++component_index) {
    HeatComponent& component = prepared.components[component_index];
    component.vertices = std::move(component_vertices[component_index]);

    const Eigen::Index local_vertex_count =
        static_cast<Eigen::Index>(component.vertices.size());
    const Eigen::Index local_face_count =
        static_cast<Eigen::Index>(component_faces[component_index].size());
    Eigen::MatrixXd local_V(local_vertex_count, 3);
    Eigen::MatrixXi local_F(local_face_count, 3);

    for (Eigen::Index local = 0; local < local_vertex_count; ++local) {
      const int32_t global = component.vertices[static_cast<size_t>(local)];
      local_V.row(local) = V.row(global);
      local_index[static_cast<size_t>(global)] = static_cast<int32_t>(local);
    }
    Eigen::MatrixXd normalized_V;
    if (!component.transform.normalize(local_V, normalized_V)) {
      for (const int32_t global : component.vertices) {
        local_index[static_cast<size_t>(global)] = -1;
      }
      component.error = "mesh coordinates do not have a finite positive span";
      continue;
    }
    local_V.swap(normalized_V);
    for (Eigen::Index local_face = 0; local_face < local_face_count; ++local_face) {
      const Face& face = component_faces[component_index][static_cast<size_t>(local_face)];
      for (Eigen::Index corner = 0; corner < 3; ++corner) {
        local_F(local_face, corner) =
            local_index[static_cast<size_t>(face[static_cast<size_t>(corner)])];
      }
    }
    for (Eigen::Index local = 0; local < local_vertex_count; ++local) {
      const int32_t global = component.vertices[static_cast<size_t>(local)];
      prepared.local_for_vertex[static_cast<size_t>(global)] =
          static_cast<int32_t>(local);
    }
    for (const int32_t global : component.vertices) {
      local_index[static_cast<size_t>(global)] = -1;
    }

    if (!has_interior_vertex(local_F, component.vertices.size())) {
      component.status = HeatComponent::Status::no_interior_vertex;
      continue;
    }

    const double average_edge = igl::avg_edge_length(local_V, local_F);
    const double t = average_edge * average_edge;
    if (!std::isfinite(t) || t <= 0.0) {
      component.error = "average edge length squared is not finite and positive";
      continue;
    }
    component.data = std::make_unique<HeatData>();
    if (igl::heat_geodesics_precompute(local_V, local_F, t, *component.data)) {
      component.status = HeatComponent::Status::ready;
    } else {
      component.status = HeatComponent::Status::failed;
      component.error = "libigl heat geodesic precomputation failed";
    }
  }
  return prepared;
}

}

// Computes heat-method distances from source vertices. The cache stores one factorization
// per positive-area component, so disconnected components do not share a singular solve.
GSP_FUNCTION("igmesh.heat_geodesic", in, out,
             gsp::input_mesh().triangles(),
             gsp::input("sources", gsp::i32).cols(1).index_of("V"),
             gsp::output("D", gsp::f64).cols(1).rows_of("V").any_value()) {
  const gsp::MeshView mesh = gsp::read_mesh(in);
  const auto sources = in.i32("sources", 1);

  static gsp::Cache<PreparedHeat> cache{4};
  const auto key = gsp::CacheKey().add(mesh.V).add(mesh.F);
  const std::shared_ptr<const PreparedHeat> prepared =
      cache.get_or_make(key, [&] { return prepare_heat(mesh); });
  for (const std::string& warning : prepared->warnings) {
    out.warn(warning);
  }

  std::vector<std::vector<int32_t>> sources_by_component(prepared->components.size());
  std::unordered_set<int32_t> unique_sources;
  size_t duplicate_sources = 0;
  for (size_t i = 0; i < sources.rows; ++i) {
    const int32_t source = sources.data[i];
    if (!unique_sources.insert(source).second) {
      ++duplicate_sources;
      continue;
    }
    const int32_t component =
        prepared->component_for_vertex[static_cast<size_t>(source)];
    if (component >= 0) {
      sources_by_component[static_cast<size_t>(component)].push_back(
          prepared->local_for_vertex[static_cast<size_t>(source)]);
    }
  }

  const double infinity = std::numeric_limits<double>::infinity();
  const double nan = std::numeric_limits<double>::quiet_NaN();
  Eigen::VectorXd distances = Eigen::VectorXd::Constant(
      static_cast<Eigen::Index>(mesh.V.rows), infinity);
  for (size_t vertex = 0; vertex < prepared->component_for_vertex.size(); ++vertex) {
    if (prepared->component_for_vertex[vertex] < 0) {
      distances(static_cast<Eigen::Index>(vertex)) = nan;
    }
  }

  size_t unreachable_values = 0;
  size_t no_interior_vertex_values = 0;
  size_t undefined_values = 0;
  size_t failed_component_values = 0;
  size_t runnable_source_components = 0;
  std::string first_precomputation_error;
  for (size_t component_index = 0;
       component_index < prepared->components.size(); ++component_index) {
    const HeatComponent& component = prepared->components[component_index];
    const std::vector<int32_t>& component_sources =
        sources_by_component[component_index];
    if (component_sources.empty()) {
      unreachable_values += component.vertices.size();
      continue;
    }
    if (component.status == HeatComponent::Status::no_interior_vertex) {
      for (const int32_t global : component.vertices) {
        distances(global) = nan;
      }
      no_interior_vertex_values += component.vertices.size();
      continue;
    }
    if (component.status != HeatComponent::Status::ready) {
      if (first_precomputation_error.empty()) {
        first_precomputation_error = component.error;
      }
      for (const int32_t global : component.vertices) {
        distances(global) = nan;
      }
      failed_component_values += component.vertices.size();
      continue;
    }
    ++runnable_source_components;

    Eigen::VectorXi gamma(static_cast<Eigen::Index>(component_sources.size()));
    std::vector<bool> is_source(component.vertices.size(), false);
    for (size_t i = 0; i < component_sources.size(); ++i) {
      gamma(static_cast<Eigen::Index>(i)) = component_sources[i];
      is_source[static_cast<size_t>(component_sources[i])] = true;
    }
    Eigen::VectorXd local_distances;
    igl::heat_geodesics_solve(*component.data, gamma, local_distances);
    double minimum_source_distance = std::numeric_limits<double>::infinity();
    for (const int32_t local_source : component_sources) {
      const double source_distance = local_distances(local_source);
      if (std::isfinite(source_distance)) {
        minimum_source_distance = std::min(minimum_source_distance, source_distance);
      }
    }
    for (size_t local = 0; local < component.vertices.size(); ++local) {
      const int32_t global = component.vertices[local];
      if (is_source[local]) {
        distances(global) = 0.0;
        continue;
      }
      const double raw_distance = local_distances(static_cast<Eigen::Index>(local));
      const double normalized_distance = raw_distance - minimum_source_distance;
      const double distance = std::scalbn(
          normalized_distance * component.transform.extent_mantissa,
          component.transform.binary_exponent);
      if (std::isfinite(distance)) {
        distances(global) = std::max(0.0, distance);
      } else {
        distances(global) = nan;
        ++undefined_values;
      }
    }
  }

  if (duplicate_sources == 1) {
    out.warn("heat_geodesic: 1 duplicate source index was ignored.");
  } else if (duplicate_sources > 1) {
    out.warn("heat_geodesic: " + std::to_string(duplicate_sources) +
             " duplicate source indices were ignored.");
  }
  if (no_interior_vertex_values == 1) {
    out.warn("heat_geodesic: 1 vertex distance is NaN because its source component has no interior vertex.");
  } else if (no_interior_vertex_values > 1) {
    out.warn("heat_geodesic: " + std::to_string(no_interior_vertex_values) +
             " vertex distances are NaN because their source components have no interior vertex.");
  }
  if (failed_component_values == 1) {
    out.warn("heat_geodesic: 1 vertex distance is NaN because libigl precomputation failed for its source component.");
  } else if (failed_component_values > 1) {
    out.warn("heat_geodesic: " + std::to_string(failed_component_values) +
             " vertex distances are NaN because libigl precomputation failed for their source components.");
  }
  if (no_interior_vertex_values + failed_component_values > 0 &&
      runnable_source_components == 0 && unreachable_values == 0) {
    if (no_interior_vertex_values > 0 && failed_component_values == 0) {
      throw gsp::Error("heat geodesic has no defined distances for a sourced component: "
                       "component has no interior vertex");
    }
    throw gsp::Error("heat geodesic precomputation failed for a component with a source: " +
                     first_precomputation_error);
  }
  if (unreachable_values > 0) {
    out.warn("heat_geodesic: " + std::to_string(unreachable_values) +
             " vertex distances are +infinity because their components have no source.");
  }
  if (undefined_values > 0) {
    if (undefined_values == 1) {
      out.warn("heat_geodesic: 1 reachable vertex distance is NaN because the heat method returned a nonfinite value.");
    } else {
      out.warn("heat_geodesic: " + std::to_string(undefined_values) +
               " reachable vertex distances are NaN because the heat method returned nonfinite values.");
    }
  }
  gsp::add(out, "D", distances);
}
