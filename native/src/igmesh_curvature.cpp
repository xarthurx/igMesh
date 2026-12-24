#include <algorithm>
#include <array>
#include <cmath>
#include <cstdint>
#include <future>
#include <limits>
#include <string>
#include <vector>

#include <igl/parallel_for.h>
#include <igl/PI.h>
#include <igl/principal_curvature.h>

#include <gsp/cache.h>
#include <gsp/eigen.h>
#include <gsp/gsp.h>

#include "igmesh_common.h"

namespace {

bool has_nonzero_area(const Eigen::MatrixXd& V, int32_t a, int32_t b, int32_t c) {
  std::array<Eigen::Vector3d, 3> points{
      V.row(a).transpose(), V.row(b).transpose(), V.row(c).transpose()};
  for (Eigen::Index axis = 0; axis < 3; ++axis) {
    double max_coordinate = 0.0;
    for (const Eigen::Vector3d& point : points) {
      max_coordinate = std::max(max_coordinate, std::abs(point(axis)));
    }
    if (max_coordinate == 0.0) {
      for (Eigen::Vector3d& point : points) {
        point(axis) = 0.0;
      }
      continue;
    }
    const int exponent = std::ilogb(max_coordinate);
    for (Eigen::Vector3d& point : points) {
      point(axis) = std::scalbn(point(axis), -exponent);
    }
  }

  const Eigen::Vector3d cross =
      (points[1] - points[0]).cross(points[2] - points[0]);
  return cross.x() != 0.0 || cross.y() != 0.0 || cross.z() != 0.0;
}

struct TangentFrames {
  std::vector<Eigen::Vector3d> normals;
  std::vector<std::vector<int32_t>> neighbors;
};

TangentFrames make_tangent_frames(const Eigen::MatrixXd& V, const Eigen::MatrixXi& F) {
  TangentFrames frames{
      std::vector<Eigen::Vector3d>(static_cast<size_t>(V.rows()), Eigen::Vector3d::Zero()),
      std::vector<std::vector<int32_t>>(static_cast<size_t>(V.rows()))};
  for (Eigen::Index f = 0; f < F.rows(); ++f) {
    const int32_t a = F(f, 0);
    const int32_t b = F(f, 1);
    const int32_t c = F(f, 2);
    const Eigen::Vector3d pa = V.row(a).transpose();
    const Eigen::Vector3d pb = V.row(b).transpose();
    const Eigen::Vector3d pc = V.row(c).transpose();
    const Eigen::Vector3d cross = (pb - pa).cross(pc - pa);
    const double length = std::hypot(cross.x(), cross.y(), cross.z());
    if (std::isfinite(length) && length > 0.0) {
      const Eigen::Vector3d unit = cross / length;
      frames.normals[static_cast<size_t>(a)] += unit;
      frames.normals[static_cast<size_t>(b)] += unit;
      frames.normals[static_cast<size_t>(c)] += unit;
    }
    frames.neighbors[static_cast<size_t>(a)].push_back(b);
    frames.neighbors[static_cast<size_t>(a)].push_back(c);
    frames.neighbors[static_cast<size_t>(b)].push_back(a);
    frames.neighbors[static_cast<size_t>(b)].push_back(c);
    frames.neighbors[static_cast<size_t>(c)].push_back(a);
    frames.neighbors[static_cast<size_t>(c)].push_back(b);
  }

  for (size_t v = 0; v < frames.neighbors.size(); ++v) {
    auto& neighbors = frames.neighbors[v];
    std::sort(neighbors.begin(), neighbors.end());
    neighbors.erase(std::unique(neighbors.begin(), neighbors.end()), neighbors.end());
    const double length = frames.normals[v].norm();
    if (std::isfinite(length) && length > 0.0) {
      frames.normals[v] /= length;
    } else {
      frames.normals[v].setZero();
    }
  }
  return frames;
}

bool fill_missing_tangent_directions(const Eigen::MatrixXd& V,
                                     Eigen::Index vertex,
                                     const TangentFrames& frames,
                                     Eigen::RowVector3d& first,
                                     Eigen::RowVector3d& second) {
  const Eigen::Vector3d normal = frames.normals[static_cast<size_t>(vertex)];
  if (!normal.allFinite() || normal.squaredNorm() == 0.0) {
    return false;
  }

  Eigen::Vector3d first_direction = first.transpose();
  Eigen::Vector3d second_direction = second.transpose();
  const bool first_missing = first_direction.squaredNorm() == 0.0;
  const bool second_missing = second_direction.squaredNorm() == 0.0;
  if (first_missing != second_missing) {
    Eigen::Vector3d known = first_missing ? second_direction : first_direction;
    known -= normal * normal.dot(known);
    const double length = std::hypot(known.x(), known.y(), known.z());
    if (!std::isfinite(length) || length == 0.0) {
      return false;
    }
    known /= length;
    if (first_missing) {
      first_direction = known.cross(normal).normalized();
    } else {
      second_direction = normal.cross(known).normalized();
    }
  } else if (first_missing && second_missing) {
    for (const int32_t neighbor : frames.neighbors[static_cast<size_t>(vertex)]) {
      const Eigen::Vector3d edge = V.row(neighbor).transpose() - V.row(vertex).transpose();
      const Eigen::Vector3d projected = edge - normal * normal.dot(edge);
      const double length = std::hypot(projected.x(), projected.y(), projected.z());
      if (std::isfinite(length) && length > 0.0) {
        first_direction = projected / length;
        second_direction = normal.cross(first_direction).normalized();
        break;
      }
    }
  }
  if (!first_direction.allFinite() || !second_direction.allFinite() ||
      first_direction.squaredNorm() == 0.0 || second_direction.squaredNorm() == 0.0) {
    return false;
  }
  first = first_direction.transpose();
  second = second_direction.transpose();
  return true;
}

bool canonicalize_direction(Eigen::RowVector3d& direction) {
  const double length = std::hypot(direction.x(), direction.y(), direction.z());
  if (!direction.allFinite() || !std::isfinite(length) || length == 0.0) {
    return false;
  }
  direction /= length;
  const double root_two = std::sqrt(2.0);
  const double root_three = std::sqrt(3.0);
  const Eigen::RowVector3d reference1(1.0, root_two, root_three);
  const Eigen::RowVector3d reference2(root_three, -1.0, root_two);
  const double dot1 = direction.dot(reference1) / std::sqrt(6.0);
  if (std::abs(dot1) >= 1e-3) {
    if (dot1 < 0.0) {
      direction = -direction;
    }
    return true;
  }
  const double dot2 = direction.dot(reference2) / std::sqrt(6.0);
  if (std::abs(dot2) >= 1e-3) {
    if (dot2 < 0.0) {
      direction = -direction;
    }
    return true;
  }
  for (Eigen::Index axis = 0; axis < 3; ++axis) {
    if (std::abs(direction(axis)) >= 0.5) {
      if (direction(axis) < 0.0) {
        direction = -direction;
      }
      return true;
    }
  }
  return false;
}

size_t count_vertices_with_large_normal_turn(
    const Eigen::MatrixXd& vertex_normals,
    const std::vector<std::vector<int32_t>>& neighbors,
    const std::vector<bool>& bad,
    unsigned radius) {
  constexpr double minimum_dot = 0.01745240643728351;
  const size_t vertex_count = static_cast<size_t>(vertex_normals.rows());
  std::vector<uint32_t> seen(vertex_count, 0);
  std::vector<int32_t> pending;
  pending.reserve(vertex_count);
  uint32_t generation = 0;
  size_t count = 0;

  for (size_t source = 0; source < vertex_count; ++source) {
    if (bad[source]) {
      continue;
    }
    if (++generation == 0) {
      std::fill(seen.begin(), seen.end(), 0);
      generation = 1;
    }

    pending.clear();
    pending.push_back(static_cast<int32_t>(source));
    seen[source] = generation;
    size_t layer_begin = 0;
    size_t layer_end = 1;
    bool found = false;
    for (unsigned depth = 0; depth < radius && !found; ++depth) {
      for (size_t row = layer_begin; row < layer_end && !found; ++row) {
        const int32_t vertex = pending[row];
        for (const int32_t neighbor : neighbors[static_cast<size_t>(vertex)]) {
          const size_t neighbor_index = static_cast<size_t>(neighbor);
          if (seen[neighbor_index] == generation) {
            continue;
          }
          seen[neighbor_index] = generation;
          const double dot = vertex_normals.row(neighbor).dot(
              vertex_normals.row(static_cast<Eigen::Index>(source)));
          if (std::isfinite(dot) && dot < minimum_dot) {
            found = true;
            break;
          }
          pending.push_back(neighbor);
        }
      }
      layer_begin = layer_end;
      layer_end = pending.size();
    }
    count += found ? 1 : 0;
  }
  return count;
}

}


struct GaussianResult {
  Eigen::VectorXd values;
  std::vector<std::string> warnings;
};

GaussianResult compute_gaussian_curvature(const Eigen::MatrixXd& V,
                                          const Eigen::MatrixXi& F) {
  const size_t vertex_count = static_cast<size_t>(V.rows());
  const double undefined = std::numeric_limits<double>::quiet_NaN();
  GaussianResult result{Eigen::VectorXd::Constant(V.rows(), 2.0 * igl::PI), {}};
  std::vector<uint8_t> referenced(vertex_count, 0);
  std::vector<uint8_t> zero_area_face_vertex(vertex_count, 0);
  std::vector<uint8_t> numerical_failure_vertex(vertex_count, 0);
  std::vector<Eigen::Index> unusable_faces;

  for (Eigen::Index face = 0; face < F.rows(); ++face) {
    const int32_t a = F(face, 0);
    const int32_t b = F(face, 1);
    const int32_t c = F(face, 2);
    referenced[static_cast<size_t>(a)] = 1;
    referenced[static_cast<size_t>(b)] = 1;
    referenced[static_cast<size_t>(c)] = 1;

    const Eigen::RowVector3d first = V.row(b) - V.row(a);
    const Eigen::RowVector3d second = V.row(c) - V.row(a);
    const Eigen::RowVector3d cross(
        first.y() * second.z() - first.z() * second.y(),
        first.z() * second.x() - first.x() * second.z(),
        first.x() * second.y() - first.y() * second.x());
    const double twice_area = std::hypot(cross.x(), cross.y(), cross.z());
    if (!cross.allFinite() || !std::isfinite(twice_area)) {
      numerical_failure_vertex[static_cast<size_t>(a)] = 1;
      numerical_failure_vertex[static_cast<size_t>(b)] = 1;
      numerical_failure_vertex[static_cast<size_t>(c)] = 1;
      unusable_faces.push_back(face);
      continue;
    }
    if (twice_area == 0.0) {
      zero_area_face_vertex[static_cast<size_t>(a)] = 1;
      zero_area_face_vertex[static_cast<size_t>(b)] = 1;
      zero_area_face_vertex[static_cast<size_t>(c)] = 1;
      unusable_faces.push_back(face);
      continue;
    }
  }

  Eigen::MatrixXi filtered_F;
  const Eigen::MatrixXi* usable_F = &F;
  if (!unusable_faces.empty()) {
    std::vector<uint8_t> excluded(static_cast<size_t>(F.rows()), 0);
    for (const Eigen::Index face : unusable_faces) {
      excluded[static_cast<size_t>(face)] = 1;
    }
    filtered_F.resize(F.rows() - static_cast<Eigen::Index>(unusable_faces.size()), 3);
    Eigen::Index target = 0;
    for (Eigen::Index face = 0; face < F.rows(); ++face) {
      if (!excluded[static_cast<size_t>(face)]) {
        filtered_F.row(target++) = F.row(face);
      }
    }
    usable_F = &filtered_F;
  }
  auto topology_future = std::async(std::launch::async, [usable_F, vertex_count] {
    return igmesh::analyze_triangle_topology(*usable_F, vertex_count);
  });
  if (usable_F->rows() > 0) {
    Eigen::MatrixXd corner_angles(usable_F->rows(), 3);
    // The corner angle is 2 atan(|u - v| / |u + v|) for the unit edge vectors u and v. This
    // form keeps its precision for small and large angles. libigl's internal_angles uses acos
    // with the law of cosines, so the two results differ by rounding.
    igl::parallel_for(usable_F->rows(), [&](Eigen::Index face) {
      for (int corner = 0; corner < 3; ++corner) {
        const int32_t previous = (*usable_F)(face, (corner + 2) % 3);
        const int32_t center = (*usable_F)(face, corner);
        const int32_t next = (*usable_F)(face, (corner + 1) % 3);
        const Eigen::RowVector3d first = V.row(previous) - V.row(center);
        const Eigen::RowVector3d second = V.row(next) - V.row(center);
        const Eigen::RowVector3d first_unit = first / first.norm();
        const Eigen::RowVector3d second_unit = second / second.norm();
        corner_angles(face, corner) = 2.0 * std::atan(
            (first_unit - second_unit).norm() / (first_unit + second_unit).norm());
      }
    }, 1);
    for (Eigen::Index face = 0; face < usable_F->rows(); ++face) {
      for (int corner = 0; corner < 3; ++corner) {
        const size_t vertex = static_cast<size_t>((*usable_F)(face, corner));
        const double angle = corner_angles(face, corner);
        if (std::isfinite(angle)) {
          result.values(static_cast<Eigen::Index>(vertex)) -= angle;
        } else {
          numerical_failure_vertex[vertex] = 1;
        }
      }
    }
  }
  const igmesh::TriangleTopology topology = topology_future.get();

  size_t zero_area_values = 0;
  size_t nonmanifold_edge_values = 0;
  size_t nonmanifold_link_values = 0;
  size_t boundary_values = 0;
  size_t isolated_values = 0;
  size_t numerical_failure_values = 0;
  for (size_t vertex = 0; vertex < vertex_count; ++vertex) {
    zero_area_values += zero_area_face_vertex[vertex] ? 1 : 0;
    nonmanifold_edge_values += topology.nonmanifold_edge_vertices[vertex] ? 1 : 0;
    nonmanifold_link_values += topology.nonmanifold_link_vertices[vertex] ? 1 : 0;
    boundary_values += topology.boundary_vertices[vertex] ? 1 : 0;
    isolated_values += referenced[vertex] ? 0 : 1;
    numerical_failure_values += numerical_failure_vertex[vertex] ? 1 : 0;
    if (zero_area_face_vertex[vertex] || topology.nonmanifold_edge_vertices[vertex] ||
        topology.nonmanifold_link_vertices[vertex] || topology.boundary_vertices[vertex] ||
        !referenced[vertex] || numerical_failure_vertex[vertex]) {
      result.values(static_cast<Eigen::Index>(vertex)) = undefined;
    }
  }

  const auto warn_values = [&result](size_t count, const std::string& reason) {
    if (count == 0) {
      return;
    }
    const std::string noun = count == 1 ? "curvature value is" : "curvature values are";
    result.warnings.push_back("gaussian_curvature: " + std::to_string(count) + " " + noun +
                              " undefined at " + reason + ".");
  };
  warn_values(zero_area_values, "vertices that touch a zero-area triangle");
  warn_values(nonmanifold_edge_values, "vertices that touch an edge with more than two incident triangles");
  warn_values(nonmanifold_link_values, "vertices with disconnected or non-cyclic incident triangle links");
  warn_values(boundary_values, "boundary vertices");
  warn_values(isolated_values, "vertices with no incident face");
  warn_values(numerical_failure_values, "vertices where normalized angle computation failed");
  return result;
}

// Computes the integrated Gaussian angle defect per vertex. Replaces IGM_gaussian_curvature; v2 declares triangles and warns for undefined vertices.
GSP_FUNCTION("igmesh.gaussian_curvature", in, out,
             gsp::input_mesh().triangles(),
             gsp::output("K", gsp::f64).cols(1).rows_of("V").any_value()) {
  const gsp::MeshView mesh = gsp::read_mesh(in);
  static gsp::Cache<GaussianResult> cache{4};
  const auto key = gsp::CacheKey().add(mesh.V).add(mesh.F);
  const std::shared_ptr<const GaussianResult> result =
      cache.get_or_make(key, [&] {
        const Eigen::MatrixXd V = igmesh::vertices(mesh);
        const Eigen::MatrixXi F = igmesh::faces(mesh);
        return compute_gaussian_curvature(V, F);
      });
  for (const std::string& warning : result->warnings) {
    out.warn(warning);
  }
  gsp::add(out, "K", result->values);
}

// Computes principal curvature directions and values per vertex. Vertices without a defined estimate get NaN values.
GSP_FUNCTION("igmesh.principal_curvature", in, out,
             gsp::input_mesh().triangles(),
             gsp::input_scalar("radius", gsp::i32)
                 .range(1, 100),  // 100 rings caps each vertex's neighborhood traversal.
             gsp::output_vectors("PD1").rows_of("V").any_value(),
             gsp::output_vectors("PD2").rows_of("V").any_value(),
             gsp::output("PV1", gsp::f64).cols(1).rows_of("V").any_value(),
             gsp::output("PV2", gsp::f64).cols(1).rows_of("V").any_value()) {
  const gsp::MeshView mesh = gsp::read_mesh(in);
  const int32_t radius = in.scalar<int32_t>("radius");

  const Eigen::MatrixXd V = igmesh::vertices(mesh);
  const Eigen::MatrixXi F = igmesh::faces(mesh);
  const double undefined = std::numeric_limits<double>::quiet_NaN();
  Eigen::MatrixXd PD1 = Eigen::MatrixXd::Constant(V.rows(), 3, undefined);
  Eigen::MatrixXd PD2 = Eigen::MatrixXd::Constant(V.rows(), 3, undefined);
  Eigen::VectorXd PV1 = Eigen::VectorXd::Constant(V.rows(), undefined);
  Eigen::VectorXd PV2 = Eigen::VectorXd::Constant(V.rows(), undefined);

  std::vector<bool> input_referenced(static_cast<size_t>(V.rows()), false);
  std::vector<bool> usable_referenced(static_cast<size_t>(V.rows()), false);
  std::vector<Eigen::Index> usable_faces;
  usable_faces.reserve(static_cast<size_t>(F.rows()));
  size_t zero_area_faces = 0;
  for (Eigen::Index f = 0; f < F.rows(); ++f) {
    const int32_t a = F(f, 0);
    const int32_t b = F(f, 1);
    const int32_t c = F(f, 2);
    input_referenced[static_cast<size_t>(a)] = true;
    input_referenced[static_cast<size_t>(b)] = true;
    input_referenced[static_cast<size_t>(c)] = true;
    if (!has_nonzero_area(V, a, b, c)) {
      ++zero_area_faces;
      continue;
    }
    usable_faces.push_back(f);
    usable_referenced[static_cast<size_t>(a)] = true;
    usable_referenced[static_cast<size_t>(b)] = true;
    usable_referenced[static_cast<size_t>(c)] = true;
  }

  if (zero_area_faces > 0) {
    const std::string noun = zero_area_faces == 1 ? "face" : "faces";
    out.warn("principal_curvature: skipped " + std::to_string(zero_area_faces) +
             " zero-area " + noun + ".");
  }
  size_t unreferenced_vertices = 0;
  size_t no_usable_face_vertices = 0;
  for (Eigen::Index v = 0; v < V.rows(); ++v) {
    const size_t index = static_cast<size_t>(v);
    if (!input_referenced[index]) {
      ++unreferenced_vertices;
    } else if (!usable_referenced[index]) {
      ++no_usable_face_vertices;
    }
  }
  if (unreferenced_vertices > 0) {
    const std::string noun = unreferenced_vertices == 1 ? "vertex" : "vertices";
    const std::string verb = unreferenced_vertices == 1 ? "has" : "have";
    const std::string pronoun = unreferenced_vertices == 1 ? "its" : "their";
    out.warn("principal_curvature: " + std::to_string(unreferenced_vertices) + " " + noun +
             " " + verb + " no incident face; " + pronoun +
             " PD1, PD2, PV1, and PV2 values are undefined.");
  }
  if (no_usable_face_vertices > 0) {
    const std::string noun = no_usable_face_vertices == 1 ? "vertex" : "vertices";
    const std::string verb = no_usable_face_vertices == 1 ? "has" : "have";
    const std::string pronoun = no_usable_face_vertices == 1 ? "its" : "their";
    out.warn("principal_curvature: " + std::to_string(no_usable_face_vertices) + " " + noun +
             " " + verb + " no nonzero-area incident face; " + pronoun +
             " PD1, PD2, PV1, and PV2 values are undefined.");
  }

  if (!usable_faces.empty()) {
    std::vector<int32_t> original_to_compact(static_cast<size_t>(V.rows()), -1);
    std::vector<Eigen::Index> compact_to_original;
    compact_to_original.reserve(static_cast<size_t>(V.rows()));
    for (Eigen::Index v = 0; v < V.rows(); ++v) {
      if (usable_referenced[static_cast<size_t>(v)]) {
        original_to_compact[static_cast<size_t>(v)] =
            static_cast<int32_t>(compact_to_original.size());
        compact_to_original.push_back(v);
      }
    }

    Eigen::MatrixXd compact_V(compact_to_original.size(), 3);
    for (size_t v = 0; v < compact_to_original.size(); ++v) {
      compact_V.row(static_cast<Eigen::Index>(v)) =
          V.row(compact_to_original[v]);
    }
    Eigen::MatrixXi usable_F(static_cast<Eigen::Index>(usable_faces.size()), 3);
    for (size_t f = 0; f < usable_faces.size(); ++f) {
      const Eigen::Index original_face = usable_faces[f];
      for (Eigen::Index k = 0; k < 3; ++k) {
        usable_F(static_cast<Eigen::Index>(f), k) =
            original_to_compact[static_cast<size_t>(F(original_face, k))];
      }
    }

    std::vector<std::vector<int32_t>> neighbors(compact_to_original.size());
    for (Eigen::Index face = 0; face < usable_F.rows(); ++face) {
      const int32_t a = usable_F(face, 0);
      const int32_t b = usable_F(face, 1);
      const int32_t c = usable_F(face, 2);
      neighbors[static_cast<size_t>(a)].push_back(b);
      neighbors[static_cast<size_t>(a)].push_back(c);
      neighbors[static_cast<size_t>(b)].push_back(a);
      neighbors[static_cast<size_t>(b)].push_back(c);
      neighbors[static_cast<size_t>(c)].push_back(a);
      neighbors[static_cast<size_t>(c)].push_back(b);
    }
    for (auto& vertex_neighbors : neighbors) {
      std::sort(vertex_neighbors.begin(), vertex_neighbors.end());
      vertex_neighbors.erase(
          std::unique(vertex_neighbors.begin(), vertex_neighbors.end()),
          vertex_neighbors.end());
    }

    std::vector<int32_t> component_by_vertex(compact_to_original.size(), -1);
    std::vector<std::vector<int32_t>> components;
    for (size_t seed = 0; seed < compact_to_original.size(); ++seed) {
      if (component_by_vertex[seed] >= 0) {
        continue;
      }
      const int32_t component = static_cast<int32_t>(components.size());
      components.emplace_back();
      std::vector<int32_t> pending{static_cast<int32_t>(seed)};
      component_by_vertex[seed] = component;
      for (size_t next = 0; next < pending.size(); ++next) {
        const int32_t vertex = pending[next];
        components.back().push_back(vertex);
        for (const int32_t neighbor : neighbors[static_cast<size_t>(vertex)]) {
          if (component_by_vertex[static_cast<size_t>(neighbor)] < 0) {
            component_by_vertex[static_cast<size_t>(neighbor)] = component;
            pending.push_back(neighbor);
          }
        }
      }
      std::sort(components.back().begin(), components.back().end());
    }

    Eigen::MatrixXd usable_V(compact_V.rows(), 3);
    std::vector<igmesh::GeometryTransform> component_scales(components.size());
    for (size_t component = 0; component < components.size(); ++component) {
      const std::vector<int32_t>& component_vertices = components[component];
      Eigen::MatrixXd raw_component(component_vertices.size(), 3);
      for (size_t local = 0; local < component_vertices.size(); ++local) {
        raw_component.row(static_cast<Eigen::Index>(local)) =
            compact_V.row(component_vertices[local]);
      }
      Eigen::MatrixXd normalized_component;
      if (!component_scales[component].normalize(raw_component,
                                                 normalized_component)) {
        throw gsp::Error("principal curvature component could not be scaled safely");
      }
      for (size_t local = 0; local < component_vertices.size(); ++local) {
        usable_V.row(component_vertices[local]) =
            normalized_component.row(static_cast<Eigen::Index>(local));
      }
    }

    Eigen::MatrixXd usable_PD1;
    Eigen::MatrixXd usable_PD2;
    Eigen::VectorXd usable_PV1;
    Eigen::VectorXd usable_PV2;
    std::vector<int> bad_vertices;
    // Preserve libigl's effective radius without calling its stdout-producing clamp.
    const unsigned effective_radius = static_cast<unsigned>(std::max<int32_t>(radius, 2));
    CurvatureCalculator curvature;
    curvature.init(usable_V, usable_F);
    curvature.sphereRadius = effective_radius;
    curvature.kRing = static_cast<int>(effective_radius);
    curvature.st = K_RING_SEARCH;
    curvature.computeCurvature();
    usable_PD1 = Eigen::MatrixXd::Zero(usable_V.rows(), 3);
    usable_PD2 = Eigen::MatrixXd::Zero(usable_V.rows(), 3);
    usable_PV1 = Eigen::VectorXd::Zero(usable_V.rows());
    usable_PV2 = Eigen::VectorXd::Zero(usable_V.rows());
    for (Eigen::Index vertex = 0; vertex < usable_V.rows(); ++vertex) {
      const size_t index = static_cast<size_t>(vertex);
      if (curvature.curv[index].size() < 2 || curvature.curvDir[index].size() < 2) {
        bad_vertices.push_back(static_cast<int>(vertex));
        continue;
      }
      usable_PV1(vertex) = curvature.curv[index][0];
      usable_PV2(vertex) = curvature.curv[index][1];
      Eigen::Vector3d first = curvature.curvDir[index][0];
      Eigen::Vector3d second = curvature.curvDir[index][1];
      const double first_length = std::hypot(first.x(), first.y(), first.z());
      const double second_length = std::hypot(second.x(), second.y(), second.z());
      if (first.allFinite() && std::isfinite(first_length) && first_length > 0.0) {
        first /= first_length;
      } else {
        first.setZero();
      }
      if (second.allFinite() && std::isfinite(second_length) && second_length > 0.0) {
        second /= second_length;
      } else {
        second.setZero();
      }
      usable_PD1.row(vertex) = first.transpose();
      usable_PD2.row(vertex) = second.transpose();
      if (first.dot(second) > 10e-6) {
        bad_vertices.push_back(static_cast<int>(vertex));
        usable_PD1.row(vertex).setZero();
        usable_PD2.row(vertex).setZero();
      }
    }

    std::vector<bool> bad(static_cast<size_t>(usable_V.rows()), false);
    for (const int vertex : bad_vertices) {
      if (vertex >= 0 && vertex < usable_V.rows()) {
        bad[static_cast<size_t>(vertex)] = true;
      }
    }
    const TangentFrames tangent_frames = make_tangent_frames(usable_V, usable_F);
    size_t bad_vertex_count = 0;
    size_t undefined_direction_outputs = 0;
    size_t undefined_curvature_outputs = 0;
    for (Eigen::Index v = 0; v < usable_V.rows(); ++v) {
      const Eigen::Index original = compact_to_original[static_cast<size_t>(v)];
      if (bad[static_cast<size_t>(v)]) {
        ++bad_vertex_count;
        continue;
      }

      const bool first_curvature_finite = std::isfinite(usable_PV1(v));
      const bool second_curvature_finite = std::isfinite(usable_PV2(v));
      const igmesh::GeometryTransform& geometry_scale = component_scales[
          static_cast<size_t>(component_by_vertex[static_cast<size_t>(v)])];
      const double first_curvature = geometry_scale.rescale_curvature(usable_PV1(v));
      const double second_curvature = geometry_scale.rescale_curvature(usable_PV2(v));
      if (first_curvature_finite && std::isfinite(first_curvature)) {
        PV1(original) = first_curvature;
      } else {
        ++undefined_curvature_outputs;
      }
      if (second_curvature_finite && std::isfinite(second_curvature)) {
        PV2(original) = second_curvature;
      } else {
        ++undefined_curvature_outputs;
      }

      Eigen::RowVector3d direction1 = usable_PD1.row(v);
      Eigen::RowVector3d direction2 = usable_PD2.row(v);
      const auto has_direction = [](const Eigen::RowVector3d& direction) {
        if (!direction.allFinite()) {
          return false;
        }
        const double length = std::hypot(direction.x(), direction.y(), direction.z());
        return std::isfinite(length) && length > 0.0;
      };
      const bool first_missing = !has_direction(direction1);
      const bool second_missing = !has_direction(direction2);
      if (first_missing) {
        direction1.setZero();
      }
      if (second_missing) {
        direction2.setZero();
      }
      if (first_missing || second_missing) {
        const bool both_missing = first_missing && second_missing;
        const bool can_synthesize_pair =
            both_missing && first_curvature_finite && second_curvature_finite &&
            usable_PV1(v) == usable_PV2(v);
        if (!both_missing || can_synthesize_pair) {
          fill_missing_tangent_directions(usable_V, v, tangent_frames,
                                          direction1, direction2);
        }
      }

      if (has_direction(direction1) && canonicalize_direction(direction1)) {
        PD1.row(original) = direction1;
      } else {
        ++undefined_direction_outputs;
      }
      if (has_direction(direction2) && canonicalize_direction(direction2)) {
        PD2.row(original) = direction2;
      } else {
        ++undefined_direction_outputs;
      }
    }
    if (bad_vertex_count > 0) {
      const std::string noun = bad_vertex_count == 1 ? "vertex" : "vertices";
      const std::string pronoun = bad_vertex_count == 1 ? "its" : "their";
      out.warn("principal_curvature: libigl marked " + std::to_string(bad_vertex_count) +
               " " + noun + " as bad; " + pronoun +
               " PD1, PD2, PV1, and PV2 outputs are undefined.");
    }
    if (undefined_direction_outputs > 0) {
      const std::string noun = undefined_direction_outputs == 1 ? "output is" : "outputs are";
      out.warn("principal_curvature: " + std::to_string(undefined_direction_outputs) +
               " principal direction " + noun + " undefined.");
    }
    if (undefined_curvature_outputs > 0) {
      const std::string noun = undefined_curvature_outputs == 1 ? "output is" : "outputs are";
      out.warn("principal_curvature: " + std::to_string(undefined_curvature_outputs) +
               " principal curvature " + noun + " undefined.");
    }
    // libigl's tangent-plane filter accepts a candidate only when the normal dot product is
    // positive. If fewer than six candidates pass, libigl uses the full neighborhood. Rounding
    // can move the dot product across zero at a 90-degree edge when the mesh rotates.
    const size_t large_turn_vertices = count_vertices_with_large_normal_turn(
        curvature.vertex_normals, neighbors, bad, effective_radius);
    if (large_turn_vertices > 0) {
      const bool singular = large_turn_vertices == 1;
      const std::string noun = singular ? "vertex" : "vertices";
      const std::string verb = singular ? "has" : "have";
      const std::string pronoun = singular ? "its" : "their";
      out.warn("principal_curvature: " + std::to_string(large_turn_vertices) + " " + noun +
               " " + verb + " a neighbor within the radius whose normal is more than 89 degrees "
               "from the vertex normal; " + pronoun +
               " PD1, PD2, PV1, and PV2 values are not reliable and can change when the mesh "
               "rotates. A smaller radius or a finer mesh reduces their number.");
    }
  }

  gsp::add(out, "PD1", PD1);
  gsp::add(out, "PD2", PD2);
  gsp::add(out, "PV1", PV1);
  gsp::add(out, "PV2", PV2);
}
