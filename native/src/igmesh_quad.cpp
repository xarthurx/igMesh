#include <algorithm>
#include <array>
#include <cmath>
#include <cstdint>
#include <limits>
#include <memory>
#include <string>
#include <utility>
#include <vector>

#include <Eigen/Eigenvalues>
#include <Eigen/Sparse>
#include <Eigen/SparseCholesky>

#include <gsp/cache.h>
#include <gsp/eigen.h>
#include <gsp/gsp.h>

#include "igmesh_common.h"

namespace {

bool is_true_quad(const Eigen::MatrixXi& F, Eigen::Index face) {
  std::array<int32_t, 4> vertices{
      F(face, 0), F(face, 1), F(face, 2), F(face, 3)};
  std::sort(vertices.begin(), vertices.end());
  return std::adjacent_find(vertices.begin(), vertices.end()) == vertices.end();
}

struct PlanarityResults {
  Eigen::VectorXd values;
  size_t coincident_quads = 0;
  size_t nonfinite_results = 0;
};

// Keep the per-face coordinates fixed-size; this path runs for every quad and iteration.
struct QuadPlanarity {
  double value;
  bool coincident;
  bool nonfinite;
};

QuadPlanarity quad_planarity(const Eigen::MatrixXd& V,
                             const Eigen::MatrixXi& F,
                             Eigen::Index face) {
  const double undefined = std::numeric_limits<double>::quiet_NaN();
  Eigen::Matrix<double, 4, 3> local_V;
  for (Eigen::Index corner = 0; corner < 4; ++corner) {
    local_V.row(corner) = V.row(F(face, corner));
  }

  if (!local_V.allFinite()) {
    return {undefined, false, true};
  }
  if ((local_V.row(0).array() == local_V.row(1).array()).all() &&
      (local_V.row(0).array() == local_V.row(2).array()).all() &&
      (local_V.row(0).array() == local_V.row(3).array()).all()) {
    return {undefined, true, false};
  }
  if (F(face, 2) == F(face, 3)) {
    return {0.0, false, false};
  }

  Eigen::RowVector3d center;
  double max_deviation = 0.0;
  for (Eigen::Index axis = 0; axis < 3; ++axis) {
    double low = local_V(0, axis);
    double high = local_V(0, axis);
    for (Eigen::Index corner = 1; corner < 4; ++corner) {
      low = std::min(low, local_V(corner, axis));
      high = std::max(high, local_V(corner, axis));
    }
    center(axis) = std::signbit(low) != std::signbit(high)
        ? low * 0.5 + high * 0.5
        : low + (high - low) * 0.5;
    for (Eigen::Index corner = 0; corner < 4; ++corner) {
      const double deviation = local_V(corner, axis) - center(axis);
      if (!std::isfinite(deviation)) {
        return {undefined, false, true};
      }
      max_deviation = std::max(max_deviation, std::abs(deviation));
    }
  }
  if (max_deviation == 0.0) {
    return {undefined, false, true};
  }

  const int binary_exponent = std::ilogb(max_deviation);
  const double extent_mantissa = std::scalbn(max_deviation, -binary_exponent);
  if (!std::isfinite(extent_mantissa) || extent_mantissa <= 0.0) {
    return {undefined, false, true};
  }
  Eigen::Matrix<double, 4, 3> normalized;
  for (Eigen::Index corner = 0; corner < 4; ++corner) {
    for (Eigen::Index axis = 0; axis < 3; ++axis) {
      const double deviation = local_V(corner, axis) - center(axis);
      normalized(corner, axis) =
          std::scalbn(deviation, -binary_exponent) / extent_mantissa;
    }
  }
  if (!normalized.allFinite()) {
    return {undefined, false, true};
  }

  const Eigen::Vector3d diagonal13 = normalized.row(2) - normalized.row(0);
  const Eigen::Vector3d diagonal24 = normalized.row(3) - normalized.row(1);
  const double length13 = std::hypot(diagonal13.x(), diagonal13.y(), diagonal13.z());
  const double length24 = std::hypot(diagonal24.x(), diagonal24.y(), diagonal24.z());
  if (!std::isfinite(length13) || !std::isfinite(length24)) {
    return {undefined, false, true};
  }
  if (length13 == 0.0 || length24 == 0.0) {
    return {0.0, false, false};
  }

  const Eigen::Vector3d diagonal_cross =
      (diagonal13 / length13).cross(diagonal24 / length24);
  const double cross_length = std::hypot(
      diagonal_cross.x(), diagonal_cross.y(), diagonal_cross.z());
  if (!std::isfinite(cross_length)) {
    return {undefined, false, true};
  }
  if (cross_length == 0.0) {
    return {0.0, false, false};
  }

  const Eigen::Vector3d offset = normalized.row(1) - normalized.row(0);
  const double average_diagonal_length = (length13 + length24) * 0.5;
  const double value =
      (diagonal_cross / cross_length).dot(offset) / average_diagonal_length;
  return std::isfinite(value)
      ? QuadPlanarity{value, false, false}
      : QuadPlanarity{undefined, false, true};
}

PlanarityResults quad_planarity_scale_invariant(const Eigen::MatrixXd& V,
                                                const Eigen::MatrixXi& F) {
  const double undefined = std::numeric_limits<double>::quiet_NaN();
  PlanarityResults result{Eigen::VectorXd::Constant(F.rows(), undefined), 0, 0};
  for (Eigen::Index face = 0; face < F.rows(); ++face) {
    const QuadPlanarity planarity = quad_planarity(V, F, face);
    result.values(face) = planarity.value;
    result.coincident_quads += planarity.coincident;
    result.nonfinite_results += planarity.nonfinite;
  }
  return result;
}

// The iterative threshold check needs only a scalar, not a face-sized result vector.
double max_abs_quad_planarity(const Eigen::MatrixXd& V, const Eigen::MatrixXi& F) {
  double maximum = 0.0;
  for (Eigen::Index face = 0; face < F.rows(); ++face) {
    const double value = quad_planarity(V, F, face).value;
    if (!std::isfinite(value)) {
      return std::numeric_limits<double>::infinity();
    }
    maximum = std::max(maximum, std::abs(value));
  }
  return maximum;
}

class DisjointSet {
 public:
  explicit DisjointSet(size_t count) : parent_(count), rank_(count, 0) {
    for (size_t i = 0; i < count; ++i) {
      parent_[i] = i;
    }
  }

  size_t find(size_t value) {
    if (parent_[value] != value) {
      parent_[value] = find(parent_[value]);
    }
    return parent_[value];
  }

  void unite(size_t left, size_t right) {
    left = find(left);
    right = find(right);
    if (left == right) {
      return;
    }
    if (rank_[left] < rank_[right]) {
      std::swap(left, right);
    }
    parent_[right] = left;
    if (rank_[left] == rank_[right]) {
      ++rank_[left];
    }
  }

 private:
  std::vector<size_t> parent_;
  std::vector<unsigned char> rank_;
};

std::vector<std::vector<size_t>> quad_components(const Eigen::MatrixXi& true_faces) {
  const size_t face_count = static_cast<size_t>(true_faces.rows());
  DisjointSet sets(face_count);
  std::vector<std::pair<int32_t, size_t>> vertex_faces;
  vertex_faces.reserve(face_count * 4);
  for (size_t face = 0; face < face_count; ++face) {
    for (Eigen::Index corner = 0; corner < 4; ++corner) {
      vertex_faces.emplace_back(
          true_faces(static_cast<Eigen::Index>(face), corner), face);
    }
  }
  std::sort(vertex_faces.begin(), vertex_faces.end());
  for (size_t begin = 0; begin < vertex_faces.size();) {
    size_t end = begin + 1;
    while (end < vertex_faces.size() &&
           vertex_faces[end].first == vertex_faces[begin].first) {
      sets.unite(vertex_faces[begin].second, vertex_faces[end].second);
      ++end;
    }
    begin = end;
  }

  std::vector<std::vector<size_t>> components;
  std::vector<size_t> component_by_root(face_count, face_count);
  for (size_t face = 0; face < face_count; ++face) {
    const size_t root = sets.find(face);
    size_t& component = component_by_root[root];
    if (component == face_count) {
      component = components.size();
      components.emplace_back();
    }
    components[component].push_back(face);
  }
  return components;
}

enum class PlanarizationStatus {
  success,
  factorization_failure,
  nonfinite_result,
};

using PlanarizationSparse = Eigen::SparseMatrix<double>;

struct PlanarizationFactorization {
  // Eigen's dense solve is const and writes only to the caller's destination.
  Eigen::SimplicialLLT<PlanarizationSparse> solver;
  bool succeeded = false;

  explicit PlanarizationFactorization(const PlanarizationSparse& system) {
    solver.compute(system);
    succeeded = solver.info() == Eigen::Success;
  }
};

PlanarizationStatus planarize_component(const Eigen::MatrixXd& input,
                                        const Eigen::MatrixXi& faces,
                                        int32_t max_iterations,
                                        double threshold,
                                        Eigen::MatrixXd& result) {
  const size_t face_count = static_cast<size_t>(faces.rows());
  const size_t vertex_count = static_cast<size_t>(input.rows());
  if (vertex_count == 0 || face_count == 0 ||
      vertex_count > static_cast<size_t>(std::numeric_limits<int>::max())) {
    return PlanarizationStatus::nonfinite_result;
  }
  if (face_count > (std::numeric_limits<size_t>::max() - vertex_count) / 16) {
    throw gsp::Error("quad component is too large to assemble safely");
  }

  // Each face contributes I - 1/4 11^T to the scalar fitting matrix.
  const double mean_diagonal =
      3.0 * static_cast<double>(face_count) / static_cast<double>(vertex_count);
  const double proximal_weight = 1e-3 * mean_diagonal;
  if (!std::isfinite(proximal_weight) || proximal_weight <= 0.0) {
    return PlanarizationStatus::nonfinite_result;
  }

  using RowMajorFaces = Eigen::Matrix<int32_t, Eigen::Dynamic, 4, Eigen::RowMajor>;
  const RowMajorFaces row_major_faces = faces;
  const gsp::ArrayView<int32_t> face_view{
      row_major_faces.data(), face_count, 4};
  const gsp::CacheKey key = gsp::CacheKey()
      .add(face_view)
      .add_value(static_cast<uint64_t>(vertex_count))
      .add_value(proximal_weight);
  static gsp::Cache<PlanarizationFactorization> factorization_cache{1};
  const std::shared_ptr<const PlanarizationFactorization> factorization =
      factorization_cache.get_or_make(key, [&] {
        std::vector<Eigen::Triplet<double>> triplets;
        triplets.reserve(face_count * 16 + vertex_count);
        for (Eigen::Index face = 0; face < faces.rows(); ++face) {
          for (int row_corner = 0; row_corner < 4; ++row_corner) {
            const int row = faces(face, row_corner);
            if (row < 0 || static_cast<size_t>(row) >= vertex_count) {
              throw gsp::Error("quad component has an invalid local vertex index");
            }
            for (int column_corner = 0; column_corner < 4; ++column_corner) {
              const int column = faces(face, column_corner);
              if (column < 0 || static_cast<size_t>(column) >= vertex_count) {
                throw gsp::Error("quad component has an invalid local vertex index");
              }
              const double value = (row_corner == column_corner ? 1.0 : 0.0) - 0.25;
              triplets.emplace_back(row, column, value);
            }
          }
        }
        // The centering fit has one constant null mode per component. This small ridge
        // makes the matrix SPD and controls its condition number. Its RHS preserves the centroid.
        for (size_t vertex = 0; vertex < vertex_count; ++vertex) {
          triplets.emplace_back(static_cast<int>(vertex), static_cast<int>(vertex),
                                proximal_weight);
        }

        PlanarizationSparse system(input.rows(), input.rows());
        system.setFromTriplets(triplets.begin(), triplets.end());
        return std::make_shared<PlanarizationFactorization>(system);
      });
  if (!factorization->succeeded) {
    return PlanarizationStatus::factorization_failure;
  }
  Eigen::MatrixXd current = input;
  for (int32_t iteration = 0; iteration < max_iterations; ++iteration) {
    const double maximum = max_abs_quad_planarity(current, faces);
    if (!std::isfinite(maximum)) {
      break;
    }
    if (maximum <= threshold) {
      break;
    }

    Eigen::MatrixXd right_hand_side = Eigen::MatrixXd::Zero(input.rows(), 3);
    for (Eigen::Index face = 0; face < faces.rows(); ++face) {
      Eigen::RowVector3d center = Eigen::RowVector3d::Zero();
      for (Eigen::Index corner = 0; corner < 4; ++corner) {
        const int vertex = faces(face, corner);
        center += current.row(vertex);
      }
      center *= 0.25;

      Eigen::Matrix<double, 4, 3> centered;
      for (Eigen::Index corner = 0; corner < 4; ++corner) {
        centered.row(corner) = current.row(faces(face, corner)) - center;
      }
      const Eigen::Matrix3d covariance = centered.transpose() * centered;
      if (!covariance.allFinite()) {
        return PlanarizationStatus::nonfinite_result;
      }
      Eigen::SelfAdjointEigenSolver<Eigen::Matrix3d> eigen(covariance);
      if (eigen.info() != Eigen::Success || !eigen.eigenvectors().allFinite()) {
        return PlanarizationStatus::nonfinite_result;
      }
      const Eigen::Vector3d normal = eigen.eigenvectors().col(0);
      const Eigen::Matrix3d projection =
          Eigen::Matrix3d::Identity() - normal * normal.transpose();
      const Eigen::Matrix<double, 4, 3> projected = centered * projection;
      for (Eigen::Index corner = 0; corner < 4; ++corner) {
        right_hand_side.row(faces(face, corner)) += projected.row(corner);
      }
    }
    right_hand_side += proximal_weight * current;
    Eigen::MatrixXd next = factorization->solver.solve(right_hand_side);
    if (factorization->solver.info() != Eigen::Success || !next.allFinite()) {
      return PlanarizationStatus::nonfinite_result;
    }
    current.swap(next);
  }

  result = std::move(current);
  return PlanarizationStatus::success;
}
}

// Measures normalized signed distance from a quad to its diagonal plane. A triangle stored as (a,b,c,c) has planarity zero.
GSP_FUNCTION("igmesh.quad_planarity", in, out,
             gsp::input_mesh().quads(),
             gsp::output("planarity", gsp::f64).cols(1).rows_of("F").any_value()) {
  const gsp::MeshView mesh = gsp::read_mesh(in);
  const Eigen::MatrixXd V = igmesh::vertices(mesh);
  const Eigen::MatrixXi F = igmesh::faces(mesh);
  PlanarityResults results = quad_planarity_scale_invariant(V, F);

  if (results.coincident_quads > 0) {
    const std::string noun = results.coincident_quads == 1 ? "quad has" : "quads have";
    out.warn("quad_planarity: " + std::to_string(results.coincident_quads) + " " + noun +
             " no defined planarity because all four points share one position.");
  }
  if (results.nonfinite_results > 0) {
    const std::string noun = results.nonfinite_results == 1 ? "quad has" : "quads have";
    out.warn("quad_planarity: " + std::to_string(results.nonfinite_results) + " " + noun +
             " no defined planarity because the arithmetic returned a nonfinite value.");
  }
  gsp::add(out, "planarity", results.values);
}

// Planarizes true quads and keeps triangle faces and vertices used only by triangles.
GSP_FUNCTION("igmesh.planarize_quads", in, out,
             gsp::input_mesh().quads(),
             gsp::input_scalar("max_iterations", gsp::i32)
                 .range(0, 1000),  // 1000 iterations cap the time of each solve.
             gsp::input_scalar("threshold", gsp::f64).greater_than(0.0),
             gsp::output_mesh().quads()) {
  const gsp::MeshView mesh = gsp::read_mesh(in);
  const Eigen::MatrixXd V = igmesh::vertices(mesh);
  const Eigen::MatrixXi F = igmesh::faces(mesh);
  const int32_t max_iterations = in.scalar<int32_t>("max_iterations");
  const double threshold = in.scalar<double>("threshold");

  std::vector<Eigen::Index> original_face_rows;
  for (Eigen::Index face = 0; face < F.rows(); ++face) {
    if (is_true_quad(F, face)) {
      original_face_rows.push_back(face);
    }
  }

  Eigen::MatrixXd planarized = V;
  size_t factorization_failures = 0;
  size_t nonfinite_results = 0;
  if (!original_face_rows.empty() && max_iterations > 0) {
    Eigen::MatrixXi true_F(static_cast<Eigen::Index>(original_face_rows.size()), 4);
    for (size_t row = 0; row < original_face_rows.size(); ++row) {
      true_F.row(static_cast<Eigen::Index>(row)) = F.row(original_face_rows[row]);
    }

    const PlanarityResults starting_planarity = quad_planarity_scale_invariant(V, true_F);
    std::vector<size_t> defined_faces;
    for (Eigen::Index face = 0; face < starting_planarity.values.rows(); ++face) {
      if (std::isfinite(starting_planarity.values(face))) {
        defined_faces.push_back(static_cast<size_t>(face));
      }
    }

    Eigen::MatrixXi defined_F(static_cast<Eigen::Index>(defined_faces.size()), 4);
    for (size_t row = 0; row < defined_faces.size(); ++row) {
      defined_F.row(static_cast<Eigen::Index>(row)) =
          true_F.row(static_cast<Eigen::Index>(defined_faces[row]));
    }

    const std::vector<std::vector<size_t>> components = quad_components(defined_F);
    std::vector<int32_t> local_index(static_cast<size_t>(V.rows()), -1);
    for (const std::vector<size_t>& component : components) {
      if (component.size() >
          static_cast<size_t>(std::numeric_limits<Eigen::Index>::max())) {
        throw gsp::Error("quad component is too large to index safely");
      }
      std::vector<int32_t> local_to_original;
      local_to_original.reserve(component.size() * 4);
      for (const size_t face : component) {
        for (Eigen::Index corner = 0; corner < 4; ++corner) {
          local_to_original.push_back(
              defined_F(static_cast<Eigen::Index>(face), corner));
        }
      }
      std::sort(local_to_original.begin(), local_to_original.end());
      local_to_original.erase(
          std::unique(local_to_original.begin(), local_to_original.end()),
          local_to_original.end());
      if (local_to_original.size() >
          static_cast<size_t>(std::numeric_limits<int>::max())) {
        throw gsp::Error("quad component has too many vertices to index safely");
      }
      for (size_t local = 0; local < local_to_original.size(); ++local) {
        local_index[static_cast<size_t>(local_to_original[local])] =
            static_cast<int32_t>(local);
      }

      Eigen::MatrixXd local_V(static_cast<Eigen::Index>(local_to_original.size()), 3);
      for (size_t local = 0; local < local_to_original.size(); ++local) {
        local_V.row(static_cast<Eigen::Index>(local)) = V.row(local_to_original[local]);
      }
      Eigen::MatrixXi local_F(static_cast<Eigen::Index>(component.size()), 4);
      for (size_t row = 0; row < component.size(); ++row) {
        for (Eigen::Index corner = 0; corner < 4; ++corner) {
          const int32_t vertex = defined_F(static_cast<Eigen::Index>(component[row]), corner);
          local_F(static_cast<Eigen::Index>(row), corner) =
              local_index[static_cast<size_t>(vertex)];
        }
      }

      Eigen::MatrixXd normalized_local_V;
      igmesh::GeometryTransform transform;
      if (!transform.normalize(local_V, normalized_local_V)) {
        nonfinite_results += component.size();
        continue;
      }
      const PlanarityResults initial =
          quad_planarity_scale_invariant(normalized_local_V, local_F);
      if (!initial.values.allFinite()) {
        nonfinite_results += component.size();
        continue;
      }
      if (initial.values.cwiseAbs().maxCoeff() <= threshold) {
        continue;
      }

      Eigen::MatrixXd local_planarized;
      const PlanarizationStatus status = planarize_component(
          normalized_local_V, local_F, max_iterations, threshold, local_planarized);
      if (status == PlanarizationStatus::factorization_failure) {
        factorization_failures += component.size();
        continue;
      }
      if (status == PlanarizationStatus::nonfinite_result) {
        nonfinite_results += component.size();
        continue;
      }

      Eigen::MatrixXd restored_local_V;
      if (!transform.restore(local_planarized, restored_local_V)) {
        nonfinite_results += component.size();
        continue;
      }
      for (size_t local = 0; local < local_to_original.size(); ++local) {
        planarized.row(local_to_original[local]) =
            restored_local_V.row(static_cast<Eigen::Index>(local));
      }
    }
  }

  Eigen::VectorXd final_planarity;
  if (!original_face_rows.empty()) {
    Eigen::MatrixXi true_F(static_cast<Eigen::Index>(original_face_rows.size()), 4);
    for (size_t row = 0; row < original_face_rows.size(); ++row) {
      true_F.row(static_cast<Eigen::Index>(row)) = F.row(original_face_rows[row]);
    }
    final_planarity = quad_planarity_scale_invariant(planarized, true_F).values;
  }

  size_t above_threshold = 0;
  size_t undefined_planarity = 0;
  for (Eigen::Index face = 0; face < final_planarity.rows(); ++face) {
    if (!std::isfinite(final_planarity(face))) {
      ++undefined_planarity;
    } else if (std::abs(final_planarity(face)) > threshold) {
      ++above_threshold;
    }
  }
  if (factorization_failures > 0) {
    const std::string noun = factorization_failures == 1 ? "quad was" : "quads were";
    out.warn("planarize_quads: " + std::to_string(factorization_failures) + " true " + noun +
             " left unchanged because the sparse fitting matrix could not be factored.");
  }
  if (nonfinite_results > 0) {
    const std::string noun = nonfinite_results == 1 ? "quad was" : "quads were";
    out.warn("planarize_quads: " + std::to_string(nonfinite_results) + " true " + noun +
             " left unchanged because the component normalization or solve returned a nonfinite result.");
  }
  if (above_threshold > 0) {
    const std::string noun = above_threshold == 1 ? "quad remains" : "quads remain";
    out.warn("planarize_quads: " + std::to_string(above_threshold) + " true " + noun +
             " above the threshold after the last iteration.");
  }
  if (undefined_planarity > 0) {
    const std::string noun = undefined_planarity == 1 ? "quad has" : "quads have";
    out.warn("planarize_quads: " + std::to_string(undefined_planarity) + " true " + noun +
             " undefined planarity after the last iteration.");
  }

  gsp::add_mesh(out, planarized, F);
}
