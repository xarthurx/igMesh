#include <algorithm>
#include <array>
#include <cmath>
#include <cstdint>
#include <limits>
#include <random>
#include <string>
#include <unordered_set>
#include <utility>
#include <vector>

#include <igl/blue_noise.h>
#include <igl/doublearea.h>

#include <gsp/eigen.h>
#include <gsp/gsp.h>

#include "igmesh_common.h"

namespace {

constexpr int32_t kRandomPointMaxCount = 1000000;
constexpr int32_t kBlueNoiseMaxCount = 10000;

enum class AreaKind { positive, zero, nonfinite };

struct ScaledArea {
  AreaKind kind = AreaKind::zero;
  double fraction = 0.0;
  int exponent = 0;
};

struct ScaledNumber {
  double fraction = 0.0;
  int exponent = 0;
};

struct ScaledVector {
  std::array<ScaledNumber, 3> components{};
  bool finite = true;
};

ScaledNumber make_scaled_number(double value, int exponent_adjustment = 0) {
  if (value == 0.0) {
    return {};
  }
  int exponent = 0;
  const double fraction = std::frexp(value, &exponent);
  return {fraction, exponent + exponent_adjustment};
}

ScaledVector scaled_difference(const Eigen::MatrixXd& V, int32_t from, int32_t to) {
  ScaledVector result;
  for (int axis = 0; axis < 3; ++axis) {
    const double a = V(from, axis);
    const double b = V(to, axis);
    if (!std::isfinite(a) || !std::isfinite(b)) {
      result.finite = false;
      return result;
    }
    double difference = b - a;
    int exponent_adjustment = 0;
    if (!std::isfinite(difference)) {
      difference = b * 0.5 - a * 0.5;
      exponent_adjustment = 1;
    }
    result.components[static_cast<size_t>(axis)] =
        make_scaled_number(difference, exponent_adjustment);
  }
  return result;
}

ScaledNumber scaled_product_difference(const ScaledNumber& a,
                                       const ScaledNumber& b,
                                       const ScaledNumber& c,
                                       const ScaledNumber& d) {
  const bool ab_is_zero = a.fraction == 0.0 || b.fraction == 0.0;
  const bool cd_is_zero = c.fraction == 0.0 || d.fraction == 0.0;
  if (ab_is_zero && cd_is_zero) {
    return {};
  }
  const double ab_high = a.fraction * b.fraction;
  const double ab_low = std::fma(a.fraction, b.fraction, -ab_high);
  const int ab_exponent = a.exponent + b.exponent;
  const double cd_high = c.fraction * d.fraction;
  const double cd_low = std::fma(c.fraction, d.fraction, -cd_high);
  const int cd_exponent = c.exponent + d.exponent;
  if (ab_is_zero) {
    return make_scaled_number(-cd_high - cd_low, cd_exponent);
  }
  if (cd_is_zero) {
    return make_scaled_number(ab_high + ab_low, ab_exponent);
  }
  const int largest_exponent = std::max(ab_exponent, cd_exponent);
  const double ab_scale = std::scalbn(1.0, ab_exponent - largest_exponent);
  const double cd_scale = std::scalbn(1.0, cd_exponent - largest_exponent);
  const double difference =
      std::fma(ab_high, ab_scale, -cd_high * cd_scale) + ab_low * ab_scale - cd_low * cd_scale;
  return make_scaled_number(difference, largest_exponent);
}

double scaled_to_common_exponent(const ScaledNumber& value, int common_exponent) {
  return std::scalbn(value.fraction, value.exponent - common_exponent);
}

ScaledArea classify_triangle_area(const Eigen::MatrixXd& V,
                                  int32_t a,
                                  int32_t b,
                                  int32_t c) {
  const ScaledVector ab = scaled_difference(V, a, b);
  const ScaledVector ac = scaled_difference(V, a, c);
  if (!ab.finite || !ac.finite) {
    return {AreaKind::nonfinite, 0.0, 0};
  }
  const std::array<ScaledNumber, 3> cross{
      scaled_product_difference(ab.components[1], ac.components[2],
                                ab.components[2], ac.components[1]),
      scaled_product_difference(ab.components[2], ac.components[0],
                                ab.components[0], ac.components[2]),
      scaled_product_difference(ab.components[0], ac.components[1],
                                ab.components[1], ac.components[0])};
  int cross_exponent = std::numeric_limits<int>::min();
  for (const ScaledNumber& component : cross) {
    if (component.fraction != 0.0) {
      cross_exponent = std::max(cross_exponent, component.exponent);
    }
  }
  if (cross_exponent == std::numeric_limits<int>::min()) {
    return {AreaKind::zero, 0.0, 0};
  }
  const double cross_length = std::hypot(
      scaled_to_common_exponent(cross[0], cross_exponent),
      scaled_to_common_exponent(cross[1], cross_exponent),
      scaled_to_common_exponent(cross[2], cross_exponent));
  int area_exponent = 0;
  const double fraction = std::frexp(0.5 * cross_length, &area_exponent);
  return {AreaKind::positive, fraction, cross_exponent + area_exponent};
}

bool area_is_larger(const ScaledArea& a, const ScaledArea& b) {
  return a.exponent > b.exponent ||
         (a.exponent == b.exponent && a.fraction > b.fraction);
}

double area_ratio(const ScaledArea& area, const ScaledArea& maximum) {
  const int exponent_difference = area.exponent - maximum.exponent;
  if (exponent_difference < std::numeric_limits<double>::min_exponent -
                                std::numeric_limits<double>::digits) {
    return 0.0;
  }
  return std::scalbn(area.fraction / maximum.fraction, exponent_difference);
}

struct AreaTable {
  std::vector<double> cumulative;
  double total = 0.0;
  size_t last_positive = 0;
  size_t skipped_zero_area_faces = 0;
  size_t skipped_nonfinite_area_faces = 0;
};

AreaTable make_area_table(const Eigen::MatrixXd& V,
                          const Eigen::MatrixXi& F) {
  AreaTable table;
  table.cumulative.resize(static_cast<size_t>(F.rows()));
  std::vector<ScaledArea> face_areas(static_cast<size_t>(F.rows()));
  ScaledArea maximum_area;
  bool has_positive_area = false;
  for (Eigen::Index f = 0; f < F.rows(); ++f) {
    const ScaledArea area = classify_triangle_area(V, F(f, 0), F(f, 1), F(f, 2));
    if (area.kind == AreaKind::nonfinite) {
      ++table.skipped_nonfinite_area_faces;
      continue;
    }
    if (area.kind == AreaKind::zero) {
      ++table.skipped_zero_area_faces;
      continue;
    }
    face_areas[static_cast<size_t>(f)] = area;
    if (!has_positive_area || area_is_larger(area, maximum_area)) {
      maximum_area = area;
      has_positive_area = true;
    }
  }
  for (Eigen::Index f = 0; f < F.rows(); ++f) {
    const ScaledArea& area = face_areas[static_cast<size_t>(f)];
    if (area.kind == AreaKind::positive) {
      const double weight = area_ratio(area, maximum_area);
      table.total += weight;
      table.cumulative[static_cast<size_t>(f)] = table.total;
      if (weight > 0.0) {
        table.last_positive = static_cast<size_t>(f);
      }
    } else {
      table.cumulative[static_cast<size_t>(f)] = table.total;
    }
  }
  if (table.total <= 0.0) {
    throw gsp::Error("the mesh surface area must be positive");
  }
  return table;
}

struct BlueNoiseFaceSet {
  Eigen::MatrixXi faces;
  std::vector<int32_t> original_face_indices;
  size_t skipped_zero_area_faces = 0;
  size_t skipped_nonfinite_area_faces = 0;
  size_t skipped_libigl_zero_area_faces = 0;
  size_t skipped_libigl_nonfinite_area_faces = 0;
};

BlueNoiseFaceSet keep_geometrically_nonzero_faces(const Eigen::MatrixXd& V,
                                                   const Eigen::MatrixXi& F) {
  BlueNoiseFaceSet result;
  std::vector<Eigen::Index> kept_rows;
  kept_rows.reserve(static_cast<size_t>(F.rows()));
  result.original_face_indices.reserve(static_cast<size_t>(F.rows()));
  for (Eigen::Index f = 0; f < F.rows(); ++f) {
    const ScaledArea area = classify_triangle_area(V, F(f, 0), F(f, 1), F(f, 2));
    if (area.kind == AreaKind::zero) {
      ++result.skipped_zero_area_faces;
      continue;
    }
    if (area.kind == AreaKind::nonfinite) {
      ++result.skipped_nonfinite_area_faces;
      continue;
    }
    kept_rows.push_back(f);
    result.original_face_indices.push_back(static_cast<int32_t>(f));
  }

  result.faces.resize(static_cast<Eigen::Index>(kept_rows.size()), 3);
  for (size_t row = 0; row < kept_rows.size(); ++row) {
    result.faces.row(static_cast<Eigen::Index>(row)) = F.row(kept_rows[row]);
  }
  return result;
}

BlueNoiseFaceSet keep_faces_with_positive_libigl_area(const Eigen::MatrixXd& normalized_V,
                                                       const Eigen::MatrixXi& F) {
  Eigen::VectorXd double_areas;
  igl::doublearea(normalized_V, F, double_areas);

  BlueNoiseFaceSet result;
  std::vector<Eigen::Index> kept_rows;
  kept_rows.reserve(static_cast<size_t>(F.rows()));
  result.original_face_indices.reserve(static_cast<size_t>(F.rows()));
  for (Eigen::Index f = 0; f < F.rows(); ++f) {
    const double area = double_areas(f);
    if (area == 0.0) {
      ++result.skipped_libigl_zero_area_faces;
      continue;
    }
    if (!std::isfinite(area) || area < 0.0) {
      ++result.skipped_libigl_nonfinite_area_faces;
      continue;
    }
    kept_rows.push_back(f);
    result.original_face_indices.push_back(static_cast<int32_t>(f));
  }

  result.faces.resize(static_cast<Eigen::Index>(kept_rows.size()), 3);
  for (size_t row = 0; row < kept_rows.size(); ++row) {
    result.faces.row(static_cast<Eigen::Index>(row)) = F.row(kept_rows[row]);
  }
  return result;
}

void warn_skipped_zero_area_faces(gsp::Writer& out,
                                  const char* function,
                                  size_t skipped_count) {
  if (skipped_count == 0) {
    return;
  }
  const std::string face_word = skipped_count == 1 ? "face" : "faces";
  out.warn(std::string(function) + ": skipped " + std::to_string(skipped_count) +
           " zero-area " + face_word + "; valid faces remain.");
}

void warn_skipped_nonfinite_area_faces(gsp::Writer& out,
                                       const char* function,
                                       size_t skipped_count) {
  if (skipped_count == 0) {
    return;
  }
  const std::string face_word = skipped_count == 1 ? "face" : "faces";
  out.warn(std::string(function) + ": skipped " + std::to_string(skipped_count) +
           " " + face_word + " with nonfinite computed area; valid faces remain.");
}

void warn_skipped_libigl_zero_area_faces(gsp::Writer& out, size_t skipped_count) {
  if (skipped_count == 0) {
    return;
  }
  const std::string face_word = skipped_count == 1 ? "face" : "faces";
  out.warn("blue_noise_points: skipped " + std::to_string(skipped_count) + " " + face_word +
           " whose area collapsed to zero in libigl arithmetic; valid faces remain.");
}

void warn_skipped_libigl_nonfinite_area_faces(gsp::Writer& out, size_t skipped_count) {
  if (skipped_count == 0) {
    return;
  }
  const std::string face_word = skipped_count == 1 ? "face" : "faces";
  out.warn("blue_noise_points: skipped " + std::to_string(skipped_count) + " " + face_word +
           " with nonfinite area in libigl arithmetic; valid faces remain.");
}

double unit_random(std::mt19937_64& generator) {
  return static_cast<double>(generator() >> 11) * 0x1.0p-53;
}

double libigl_surface_area(const Eigen::MatrixXd& V, const Eigen::MatrixXi& F) {
  Eigen::VectorXd double_areas;
  igl::doublearea(V, F, double_areas);
  double total = 0.0;
  for (Eigen::Index f = 0; f < double_areas.rows(); ++f) {
    const double double_area = double_areas(f);
    if (!std::isfinite(double_area) || double_area <= 0.0) {
      throw gsp::Error("face " + std::to_string(f) +
                       " has no positive area in libigl blue-noise arithmetic");
    }
    total += double_area * 0.5;
    if (!std::isfinite(total)) {
      throw gsp::Error("total mesh area became nonfinite at face " + std::to_string(f));
    }
  }
  if (total <= 0.0) {
    throw gsp::Error("the mesh surface area must be positive in libigl blue-noise arithmetic");
  }
  return total;
}

Eigen::MatrixXd normalize_referenced_vertices(const Eigen::MatrixXd& V,
                                               const Eigen::MatrixXi& F) {
  const Eigen::RowVector3d origin = V.row(F(0, 0));
  double coordinate_scale = 0.0;
  bool requires_scaled_subtraction = false;
  std::unordered_set<int32_t> referenced;
  for (Eigen::Index f = 0; f < F.rows(); ++f) {
    for (Eigen::Index k = 0; k < F.cols(); ++k) {
      const int32_t vertex = F(f, k);
      const Eigen::RowVector3d offset = V.row(vertex) - origin;
      if (!offset.allFinite()) {
        requires_scaled_subtraction = true;
      } else {
        coordinate_scale = std::max(coordinate_scale, offset.cwiseAbs().maxCoeff());
      }
      referenced.insert(vertex);
    }
  }

  Eigen::MatrixXd normalized = Eigen::MatrixXd::Zero(V.rows(), 3);
  if (requires_scaled_subtraction) {
    coordinate_scale = 0.0;
    for (const int32_t vertex : referenced) {
      if (!V.row(vertex).allFinite()) {
        throw gsp::Error("mesh coordinates must be finite for blue-noise sampling");
      }
      coordinate_scale =
          std::max(coordinate_scale, V.row(vertex).cwiseAbs().maxCoeff());
    }
    if (!std::isfinite(coordinate_scale) || coordinate_scale <= 0.0) {
      throw gsp::Error("mesh extent must be finite and positive for blue-noise sampling");
    }
    const Eigen::RowVector3d scaled_origin = origin / coordinate_scale;
    for (const int32_t vertex : referenced) {
      normalized.row(vertex) = V.row(vertex) / coordinate_scale - scaled_origin;
      if (!normalized.row(vertex).allFinite() ||
          normalized.row(vertex).cwiseAbs().maxCoeff() > 2.000000000000001) {
        throw gsp::Error("scaled mesh coordinates exceed the blue-noise normalization range");
      }
    }
  } else {
    if (!std::isfinite(coordinate_scale) || coordinate_scale <= 0.0) {
      throw gsp::Error("mesh extent must be finite and positive for blue-noise sampling");
    }
    for (const int32_t vertex : referenced) {
      normalized.row(vertex) = (V.row(vertex) - origin) / coordinate_scale;
    }
  }
  return normalized;
}

void validate_blue_noise_bounds(const Eigen::MatrixXd& V,
                                const Eigen::MatrixXi& F,
                                double area,
                                double radius) {
  const double s = radius / std::sqrt(3.0);
  const double radius_squared = radius * radius;
  if (!std::isfinite(radius) || radius <= 0.0 || !std::isfinite(s) || s <= 0.0 ||
      !std::isfinite(radius_squared) || radius_squared <= 0.0) {
    throw gsp::Error("blue-noise radius is not finite and positive");
  }

  double expected = area * (std::acos(-1.0) * std::sqrt(3.0) / 6.0) /
                    (std::acos(-1.0) * radius_squared / 4.0);
  const double candidate_count = 30.0 * expected;
  if (!std::isfinite(candidate_count) || candidate_count < 1.0 || candidate_count > 1000000.0) {
    throw gsp::Error("blue-noise candidate count must be from 1 to 1000000");
  }

  Eigen::Vector3d minimum = Eigen::Vector3d::Constant(std::numeric_limits<double>::infinity());
  Eigen::Vector3d maximum = Eigen::Vector3d::Constant(-std::numeric_limits<double>::infinity());
  for (Eigen::Index f = 0; f < F.rows(); ++f) {
    for (Eigen::Index k = 0; k < F.cols(); ++k) {
      const Eigen::Vector3d point = V.row(F(f, k)).transpose();
      minimum = minimum.cwiseMin(point);
      maximum = maximum.cwiseMax(point);
    }
  }
  const Eigen::Vector3d extent = maximum - minimum;
  if (!extent.allFinite()) {
    throw gsp::Error("mesh extent is too large for blue-noise sampling");
  }
  constexpr double kMaxGridWidth = 2000000.0;
  if ((extent / s).maxCoeff() > kMaxGridWidth) {
    throw gsp::Error("mesh extent exceeds the blue-noise grid range");
  }
}

}

// Samples points in proportion to triangle area. It accepts a seed and skips unusable faces.
GSP_FUNCTION("igmesh.random_points", in, out,
             gsp::input_mesh().triangles(),
             // One million points needs about 56 MB for working and output arrays.
             gsp::input_scalar("count", gsp::i32).range(0, kRandomPointMaxCount),
             gsp::input_scalar("seed", gsp::i64).any_value(),
             gsp::output_points("P"),
             gsp::output("face", gsp::i32).cols(1).rows_of("P").index_of("F")) {
  const gsp::MeshView mesh = gsp::read_mesh(in);
  const int32_t count = in.scalar<int32_t>("count");
  if (count == 0) {
    igmesh::add_empty_samples(out);
    return;
  }
  if (mesh.F.rows == 0) {
    throw gsp::Error("the mesh has no faces, but count is " + std::to_string(count));
  }

  const Eigen::MatrixXd V = igmesh::vertices(mesh);
  const Eigen::MatrixXi F = igmesh::faces(mesh);
  const AreaTable areas = make_area_table(V, F);
  warn_skipped_zero_area_faces(out, "random_points", areas.skipped_zero_area_faces);
  warn_skipped_nonfinite_area_faces(out, "random_points", areas.skipped_nonfinite_area_faces);
  const int64_t seed = in.scalar<int64_t>("seed");
  std::mt19937_64 generator(static_cast<uint64_t>(seed));
  const size_t n = static_cast<size_t>(count);
  Eigen::MatrixXd points(static_cast<Eigen::Index>(n), 3);
  Eigen::VectorXi sampled_faces(static_cast<Eigen::Index>(n));

  for (size_t sample = 0; sample < n; ++sample) {
    const double target = unit_random(generator) * areas.total;
    const auto found = std::upper_bound(areas.cumulative.begin(), areas.cumulative.end(), target);
    const size_t face = found == areas.cumulative.end()
                            ? areas.last_positive
                            : static_cast<size_t>(found - areas.cumulative.begin());
    const double root = std::sqrt(unit_random(generator));
    const double second = unit_random(generator);
    const Eigen::Index a = F(static_cast<Eigen::Index>(face), 0);
    const Eigen::Index b = F(static_cast<Eigen::Index>(face), 1);
    const Eigen::Index c = F(static_cast<Eigen::Index>(face), 2);
    for (Eigen::Index axis = 0; axis < 3; ++axis) {
      const double bc = std::lerp(V(b, axis), V(c, axis), second);
      points(static_cast<Eigen::Index>(sample), axis) = std::lerp(V(a, axis), bc, root);
    }
    sampled_faces(static_cast<Eigen::Index>(sample)) = static_cast<int32_t>(face);
  }
  gsp::add(out, "P", points);
  gsp::add(out, "face", sampled_faces);
}

// Samples blue-noise points from triangles. It accepts a seed, filters unusable faces, normalizes coordinates, and restores face indexes.
// P and face can vary across standard-library platforms.
GSP_FUNCTION("igmesh.blue_noise_points", in, out,
             gsp::input_mesh().triangles(),
             // Ten thousand points bounds libigl's candidate array and hash tables.
             gsp::input_scalar("count", gsp::i32).range(0, kBlueNoiseMaxCount),
             gsp::input_scalar("seed", gsp::i64).any_value(),
             gsp::output_points("P").any_value(),
             gsp::output("face", gsp::i32).cols(1).rows_of("P").index_of("F")) {
  const gsp::MeshView mesh = gsp::read_mesh(in);
  const int32_t count = in.scalar<int32_t>("count");
  if (count == 0) {
    igmesh::add_empty_samples(out);
    return;
  }
  if (mesh.F.rows == 0) {
    throw gsp::Error("the mesh has no faces, but count is " + std::to_string(count));
  }

  const Eigen::MatrixXd V = igmesh::vertices(mesh);
  const Eigen::MatrixXi F = igmesh::faces(mesh);
  BlueNoiseFaceSet filtered_faces = keep_geometrically_nonzero_faces(V, F);
  if (filtered_faces.faces.rows() == 0) {
    throw gsp::Error("the mesh has no positive finite-area faces for blue-noise sampling");
  }
  const Eigen::MatrixXd initial_normalized_V =
      normalize_referenced_vertices(V, filtered_faces.faces);
  BlueNoiseFaceSet rechecked_faces =
      keep_faces_with_positive_libigl_area(initial_normalized_V, filtered_faces.faces);
  for (int32_t& original_face : rechecked_faces.original_face_indices) {
    original_face = filtered_faces.original_face_indices[static_cast<size_t>(original_face)];
  }
  rechecked_faces.skipped_zero_area_faces += filtered_faces.skipped_zero_area_faces;
  rechecked_faces.skipped_nonfinite_area_faces += filtered_faces.skipped_nonfinite_area_faces;
  filtered_faces = std::move(rechecked_faces);
  if (filtered_faces.faces.rows() == 0) {
    throw gsp::Error("the mesh has no positive finite-area faces for blue-noise sampling");
  }
  const Eigen::MatrixXd& normalized_V = initial_normalized_V;
  const double surface_area = libigl_surface_area(normalized_V, filtered_faces.faces);
  const int64_t seed = in.scalar<int64_t>("seed");
  constexpr double kDensity = 0.6162910373;
  const double radius = std::sqrt((surface_area / (static_cast<double>(count) * kDensity)) /
                                  std::acos(-1.0));
  validate_blue_noise_bounds(normalized_V, filtered_faces.faces, surface_area, radius);

  Eigen::MatrixXd barycentric;
  Eigen::VectorXi sampled_faces;
  Eigen::MatrixXd libigl_points;
  std::mt19937_64 generator(static_cast<uint64_t>(seed));
  igl::blue_noise(normalized_V, filtered_faces.faces, radius, barycentric, sampled_faces,
                  libigl_points, generator);
  if (barycentric.cols() != 3 || barycentric.rows() != sampled_faces.rows()) {
    throw gsp::Error("libigl blue-noise sampling returned inconsistent barycentric coordinates");
  }
  Eigen::MatrixXd points(barycentric.rows(), 3);
  size_t undefined_point_count = 0;
  for (Eigen::Index i = 0; i < sampled_faces.rows(); ++i) {
    const int32_t local_face = sampled_faces(i);
    if (local_face < 0 || static_cast<size_t>(local_face) >=
                              filtered_faces.original_face_indices.size()) {
      throw gsp::Error("libigl blue-noise sampling returned an invalid face index");
    }
    const int32_t original_face =
        filtered_faces.original_face_indices[static_cast<size_t>(local_face)];
    sampled_faces(i) = original_face;

    const double b0 = barycentric(i, 0);
    const double b1 = barycentric(i, 1);
    const double b2 = barycentric(i, 2);
    const double barycentric_sum = b0 + b1 + b2;
    if (!std::isfinite(b0) || !std::isfinite(b1) || !std::isfinite(b2) ||
        b0 < 0.0 || b1 < 0.0 || b2 < 0.0 || !std::isfinite(barycentric_sum) ||
        barycentric_sum <= 0.0) {
      points.row(i).setConstant(std::numeric_limits<double>::quiet_NaN());
      ++undefined_point_count;
      continue;
    }

    const double w0 = b0 / barycentric_sum;
    const double w1 = b1 / barycentric_sum;
    const double w2 = b2 / barycentric_sum;
    const double first_weight_sum = w0 + w1;
    const Eigen::Index a = F(original_face, 0);
    const Eigen::Index b = F(original_face, 1);
    const Eigen::Index c = F(original_face, 2);
    for (Eigen::Index axis = 0; axis < 3; ++axis) {
      if (first_weight_sum == 0.0) {
        points(i, axis) = V(c, axis);
      } else {
        const double ab = std::lerp(V(a, axis), V(b, axis), w1 / first_weight_sum);
        points(i, axis) = std::lerp(ab, V(c, axis), w2);
      }
    }
  }
  gsp::add(out, "P", points);
  gsp::add(out, "face", sampled_faces);
  warn_skipped_zero_area_faces(out, "blue_noise_points", filtered_faces.skipped_zero_area_faces);
  warn_skipped_nonfinite_area_faces(out, "blue_noise_points",
                                    filtered_faces.skipped_nonfinite_area_faces);
  warn_skipped_libigl_zero_area_faces(out, filtered_faces.skipped_libigl_zero_area_faces);
  warn_skipped_libigl_nonfinite_area_faces(out, filtered_faces.skipped_libigl_nonfinite_area_faces);
  if (undefined_point_count != 0) {
    const std::string point_phrase =
        undefined_point_count == 1 ? "sampled point row" : "sampled point rows";
    out.warn("blue_noise_points: set " + std::to_string(undefined_point_count) + " " + point_phrase +
             " to NaN because libigl produced invalid barycentric coordinates.");
  }
}
