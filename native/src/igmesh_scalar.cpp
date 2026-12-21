#include <algorithm>
#include <array>
#include <cmath>
#include <cstdint>
#include <limits>
#include <string>
#include <tuple>
#include <vector>

#include <gsp/cache.h>
#include <gsp/eigen.h>
#include <gsp/gsp.h>

#include "igmesh_common.h"

namespace {

struct Sum {
  double value = 0.0;
  double correction = 0.0;

  void add(double term) {
    const double adjusted = term - correction;
    const double next = value + adjusted;
    correction = (next - value) - adjusted;
    value = next;
  }
};

void warn_center_and_volume(gsp::Writer& out, const std::string& reason) {
  out.warn("centroid: 1 center and 1 volume are undefined because " + reason + ".");
}

void warn_centroid_value(gsp::Writer& out, const std::string& reason) {
  out.warn("centroid: 1 center is undefined because " + reason + ".");
}

void warn_count(gsp::Writer& out,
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

Eigen::Index face_vertex_count(const Eigen::MatrixXi& F, Eigen::Index face) {
  return F.cols() == 3 || F(face, 2) == F(face, 3) ? 3 : 4;
}

double mean_finite_values(const double* values, Eigen::Index count) {
  double scale = 0.0;
  for (Eigen::Index i = 0; i < count; ++i) {
    scale = std::max(scale, std::abs(values[i]));
  }
  if (scale == 0.0) {
    return 0.0;
  }
  double sum = 0.0;
  for (Eigen::Index i = 0; i < count; ++i) {
    sum += values[i] / scale;
  }
  return (sum / static_cast<double>(count)) * scale;
}

}  // namespace

// Computes the centroid and signed volume of a closed triangle mesh. Replaces IGM_centroid; v2 returns the volume and NaN for undefined values.
GSP_FUNCTION("igmesh.centroid", in, out,
             gsp::input_mesh().triangles(),
             gsp::output_points("center").rows(1).any_value(),
             gsp::output_scalar("volume", gsp::f64).any_value()) {
  const gsp::MeshView input = gsp::read_mesh(in);
  const Eigen::MatrixXd V = igmesh::vertices(input);
  const Eigen::MatrixXi F = igmesh::faces(input);
  Eigen::MatrixXd center = Eigen::MatrixXd::Constant(
      1, 3, std::numeric_limits<double>::quiet_NaN());
  double volume = std::numeric_limits<double>::quiet_NaN();

  if (F.rows() == 0) {
    volume = 0.0;
    warn_centroid_value(out, "the mesh has no faces");
    gsp::add(out, "center", center);
    out.add_f64("volume", &volume, 1, 1);
    return;
  }

  static gsp::Cache<igmesh::TriangleTopology> topology_cache{4};
  const gsp::CacheKey topology_key = gsp::CacheKey().add(input.F);
  const std::shared_ptr<const igmesh::TriangleTopology> cached_surface =
      topology_cache.get_or_make(topology_key, [&] {
        const size_t vertex_count = static_cast<size_t>(F.maxCoeff()) + 1;
        return igmesh::analyze_triangle_topology(F, vertex_count);
      });
  const igmesh::TriangleTopology& surface = *cached_surface;
  if (surface.boundary_edges > 0) {
    const std::string noun = surface.boundary_edges == 1 ? "boundary edge" : "boundary edges";
    warn_center_and_volume(
        out, "the surface has " + std::to_string(surface.boundary_edges) + " " + noun);
  }
  if (surface.nonmanifold_edges > 0) {
    const std::string noun = surface.nonmanifold_edges == 1
        ? "edge with more than two incident sides"
        : "edges with more than two incident sides";
    warn_center_and_volume(
        out, "the surface has " + std::to_string(surface.nonmanifold_edges) +
                 " " + noun);
  }
  if (surface.inconsistent_edges > 0) {
    const std::string noun = surface.inconsistent_edges == 1
        ? "shared edge with the same direction"
        : "shared edges with the same direction";
    warn_center_and_volume(
        out, "the surface has " + std::to_string(surface.inconsistent_edges) +
                 " " + noun);
  }
  if (surface.nonmanifold_vertices > 0) {
    const std::string noun = surface.nonmanifold_vertices == 1 ? "vertex" : "vertices";
    warn_center_and_volume(
        out, "the surface has " + std::to_string(surface.nonmanifold_vertices) +
                 " " + noun + " with disconnected or non-cyclic incident triangle links");
  }
  if (!surface.is_closed_oriented_manifold()) {
    gsp::add(out, "center", center);
    out.add_f64("volume", &volume, 1, 1);
    return;
  }

  const Eigen::RowVector3d reference = V.row(F(0, 0));
  Sum volume_sum;
  std::array<Sum, 3> moment_sums;
  for (Eigen::Index f = 0; f < F.rows(); ++f) {
    const Eigen::RowVector3d a = V.row(F(f, 0)) - reference;
    const Eigen::RowVector3d b = V.row(F(f, 1)) - reference;
    const Eigen::RowVector3d c = V.row(F(f, 2)) - reference;
    const Eigen::RowVector3d cross(
        b.y() * c.z() - b.z() * c.y(),
        b.z() * c.x() - b.x() * c.z(),
        b.x() * c.y() - b.y() * c.x());
    const double face_volume =
        (a.x() * cross.x() + a.y() * cross.y() + a.z() * cross.z()) / 6.0;
    volume_sum.add(face_volume);
    for (Eigen::Index axis = 0; axis < 3; ++axis) {
      moment_sums[static_cast<size_t>(axis)].add(
          face_volume * (a(axis) + b(axis) + c(axis)) / 4.0);
    }
  }

  volume = volume_sum.value;
  if (!std::isfinite(volume)) {
    warn_center_and_volume(out, "the signed volume is not finite");
    volume = std::numeric_limits<double>::quiet_NaN();
  } else if (volume == 0.0) {
    warn_centroid_value(out, "the closed surface has zero signed volume");
  } else {
    bool finite_center = true;
    for (Eigen::Index axis = 0; axis < 3; ++axis) {
      const double coordinate =
          reference(axis) + moment_sums[static_cast<size_t>(axis)].value / volume;
      if (!std::isfinite(coordinate)) {
        finite_center = false;
      } else {
        center(0, axis) = coordinate;
      }
    }
    if (!finite_center) {
      center.setConstant(std::numeric_limits<double>::quiet_NaN());
      warn_centroid_value(out, "the center is outside the finite coordinate range");
    }
  }

  gsp::add(out, "center", center);
  out.add_f64("volume", &volume, 1, 1);
}

// Computes the mean point of each input face. Replaces IGM_barycenter; a marker triangle counts its three vertices once.
GSP_FUNCTION("igmesh.face_barycenters", in, out,
             gsp::input_mesh(),
             gsp::output_points("barycenters").rows_of("F").any_value()) {
  const gsp::MeshView input = gsp::read_mesh(in);
  const Eigen::MatrixXd V = igmesh::vertices(input);
  const Eigen::MatrixXi F = igmesh::faces(input);
  Eigen::MatrixXd barycenters = Eigen::MatrixXd::Constant(
      F.rows(), 3, std::numeric_limits<double>::quiet_NaN());
  size_t invalid_values = 0;

  for (Eigen::Index f = 0; f < F.rows(); ++f) {
    const Eigen::Index count = face_vertex_count(F, f);
    for (Eigen::Index axis = 0; axis < 3; ++axis) {
      const double origin = V(F(f, 0), axis);
      double offset = 0.0;
      for (Eigen::Index c = 0; c < count; ++c) {
        offset += (V(F(f, c), axis) - origin) / static_cast<double>(count);
      }
      const double value = origin + offset;
      if (std::isfinite(value)) {
        barycenters(f, axis) = value;
      } else {
        ++invalid_values;
        break;
      }
    }
  }
  warn_count(out, "face_barycenters", invalid_values,
             "barycenter is undefined", "barycenters are undefined",
             "because the computed mean is not finite");
  gsp::add(out, "barycenters", barycenters);
}

// Averages vertex values over each input face. Replaces IGM_remap_VtoF; marker triangles count each vertex once.
GSP_FUNCTION("igmesh.vertex_to_face_values", in, out,
             gsp::input_mesh(),
             gsp::input("vertex_values", gsp::f64).cols(1).rows_of("V").any_value(),
             gsp::output("face_values", gsp::f64).cols(1).rows_of("F").any_value()) {
  const Eigen::MatrixXi F = igmesh::faces(gsp::read_mesh(in));
  const Eigen::VectorXd vertex_values =
      gsp::to_eigen<Eigen::VectorXd>(in.f64("vertex_values", 1));
  Eigen::VectorXd face_values = Eigen::VectorXd::Constant(
      F.rows(), std::numeric_limits<double>::quiet_NaN());
  size_t nonfinite_faces = 0;
  size_t nonfinite_results = 0;

  for (Eigen::Index f = 0; f < F.rows(); ++f) {
    const Eigen::Index count = face_vertex_count(F, f);
    std::array<double, 4> values{};
    bool finite = true;
    for (Eigen::Index c = 0; c < count; ++c) {
      values[static_cast<size_t>(c)] = vertex_values(F(f, c));
      finite = finite && std::isfinite(values[static_cast<size_t>(c)]);
    }
    if (!finite) {
      ++nonfinite_faces;
      continue;
    }
    const double mean = mean_finite_values(values.data(), count);
    if (std::isfinite(mean)) {
      face_values(f) = mean;
    } else {
      ++nonfinite_results;
    }
  }

  warn_count(out, "vertex_to_face_values", nonfinite_faces,
             "face value is undefined", "face values are undefined",
             "because a referenced vertex value is nonfinite");
  warn_count(out, "vertex_to_face_values", nonfinite_results,
             "face value is undefined", "face values are undefined",
             "because the computed mean is not finite");
  gsp::add(out, "face_values", face_values);
}

// Averages each input face value once at each distinct vertex. Replaces IGM_remap_FtoV; isolated or nonfinite-incident vertices return NaN.
GSP_FUNCTION("igmesh.face_to_vertex_values", in, out,
             gsp::input_mesh(),
             gsp::input("face_values", gsp::f64).cols(1).rows_of("F").any_value(),
             gsp::output("vertex_values", gsp::f64).cols(1).rows_of("V").any_value()) {
  const gsp::MeshView input = gsp::read_mesh(in);
  const Eigen::MatrixXi F = igmesh::faces(input);
  const Eigen::VectorXd source_values =
      gsp::to_eigen<Eigen::VectorXd>(in.f64("face_values", 1));
  const Eigen::Index vertex_count = static_cast<Eigen::Index>(input.V.rows);
  const size_t vertex_count_size = static_cast<size_t>(vertex_count);
  std::vector<size_t> incident_counts(vertex_count_size, 0);
  std::vector<double> sums(vertex_count_size, 0.0);
  std::vector<bool> nonfinite_incident(vertex_count_size, false);

  for (Eigen::Index f = 0; f < F.rows(); ++f) {
    const Eigen::Index count = face_vertex_count(F, f);
    for (Eigen::Index c = 0; c < count; ++c) {
      const int32_t vertex = F(f, c);
      bool repeated = false;
      for (Eigen::Index previous = 0; previous < c; ++previous) {
        repeated = repeated || F(f, previous) == vertex;
      }
      if (!repeated) {
        ++incident_counts[static_cast<size_t>(vertex)];
      }
    }
  }

  for (Eigen::Index f = 0; f < F.rows(); ++f) {
    const Eigen::Index count = face_vertex_count(F, f);
    const double value = source_values(f);
    for (Eigen::Index c = 0; c < count; ++c) {
      const int32_t vertex = F(f, c);
      bool repeated = false;
      for (Eigen::Index previous = 0; previous < c; ++previous) {
        repeated = repeated || F(f, previous) == vertex;
      }
      if (repeated) {
        continue;
      }
      const size_t index = static_cast<size_t>(vertex);
      if (std::isfinite(value)) {
        sums[index] += value / static_cast<double>(incident_counts[index]);
      } else {
        nonfinite_incident[index] = true;
      }
    }
  }

  Eigen::VectorXd vertex_values = Eigen::VectorXd::Constant(
      vertex_count, std::numeric_limits<double>::quiet_NaN());
  size_t isolated_vertices = 0;
  size_t nonfinite_vertices = 0;
  size_t nonfinite_results = 0;
  for (Eigen::Index v = 0; v < vertex_count; ++v) {
    const size_t index = static_cast<size_t>(v);
    if (nonfinite_incident[index]) {
      ++nonfinite_vertices;
    } else if (incident_counts[index] == 0) {
      ++isolated_vertices;
    } else if (std::isfinite(sums[index])) {
      vertex_values(v) = sums[index];
    } else {
      ++nonfinite_results;
    }
  }

  warn_count(out, "face_to_vertex_values", nonfinite_vertices,
             "vertex value is undefined", "vertex values are undefined",
             "because an incident source face value is nonfinite");
  warn_count(out, "face_to_vertex_values", isolated_vertices,
             "vertex value is undefined", "vertex values are undefined",
             "because the vertex has no incident face");
  warn_count(out, "face_to_vertex_values", nonfinite_results,
             "vertex value is undefined", "vertex values are undefined",
             "because the computed mean is not finite");
  gsp::add(out, "vertex_values", vertex_values);
}
