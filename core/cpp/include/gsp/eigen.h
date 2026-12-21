// GeoSharPlus core: optional adapters between bundles and Eigen.
//
// This header needs Eigen 3.4 or later. The other core files do not use Eigen.
#pragma once

#include <cstddef>
#include <limits>
#include <string>
#include <string_view>
#include <type_traits>

#include <Eigen/Core>

#include "gsp/gsp.h"

namespace gsp {

// A dense matrix with row-major storage. A bundle array has the same element order.
template <class T>
using RowMatrix = Eigen::Matrix<T, Eigen::Dynamic, Eigen::Dynamic, Eigen::RowMajor>;

namespace detail {

// Converts a row or column count to the index type of Eigen.
inline Eigen::Index eigen_index(size_t n) {
  if (n > static_cast<size_t>(std::numeric_limits<Eigen::Index>::max())) {
    throw BadInput("an array with " + std::to_string(n) + " rows or columns is too large for Eigen");
  }
  return static_cast<Eigen::Index>(n);
}

// Returns true if a size of an Eigen type accepts n. A dynamic size accepts each n.
inline bool eigen_size_fits(int eigen_size, size_t n) {
  return eigen_size == Eigen::Dynamic || static_cast<size_t>(eigen_size) == n;
}

// Returns a size of an Eigen type as text. A dynamic size is "n".
inline std::string eigen_size_text(int eigen_size) {
  return eigen_size == Eigen::Dynamic ? "n" : std::to_string(eigen_size);
}

}  // namespace detail

// Returns a view of an input array as an Eigen matrix. The view does not copy the data.
// It is valid only until the function returns.
//
//   const auto V = gsp::map(in.f64("V", 3));
template <class T>
Eigen::Map<const RowMatrix<T>> map(const ArrayView<T>& a) {
  return Eigen::Map<const RowMatrix<T>>(a.data, detail::eigen_index(a.rows),
                                        detail::eigen_index(a.cols));
}

// Copies an input array into a dense Eigen type. The Eigen type can have a different
// storage order and a different scalar type: a static_cast converts each element.
// Throws BadInput if a fixed size of the Eigen type is not equal to the array shape.
//
//   const auto V = gsp::to_eigen<Eigen::MatrixXd>(in.f64("V", 3));
//   const auto F = gsp::to_eigen<Eigen::MatrixXi>(in.i32("F", 3));
template <class Derived, class T>
Derived to_eigen(const ArrayView<T>& a) {
  const int rows = Derived::RowsAtCompileTime;
  const int cols = Derived::ColsAtCompileTime;
  if (!detail::eigen_size_fits(rows, a.rows) || !detail::eigen_size_fits(cols, a.cols)) {
    throw BadInput("an array has the shape " + std::to_string(a.rows) + " x " +
                   std::to_string(a.cols) + ", but the function needs the shape " +
                   detail::eigen_size_text(rows) + " x " + detail::eigen_size_text(cols));
  }
  return map(a).template cast<typename Derived::Scalar>();
}

// Adds a dense Eigen matrix, array or expression to the output with the name `name`.
// The element order of the output is row-major for each storage order of m.
// The scalar type must be double, float, int32_t or int64_t.
//
//   gsp::add(out, "N", N);
template <class Derived>
void add(Writer& out, std::string_view name, const Eigen::DenseBase<Derived>& m) {
  using T = typename Derived::Scalar;
  static_assert(std::is_same_v<T, double> || std::is_same_v<T, float> ||
                    std::is_same_v<T, int32_t> || std::is_same_v<T, int64_t>,
                "gsp::add: the scalar type must be double, float, int32_t or int64_t. "
                "Use cast<>() to convert the matrix.");
  // Evaluate the matrix directly into the storage of the writer.
  T* data = out.alloc_array<T>(name, static_cast<size_t>(m.rows()), static_cast<size_t>(m.cols()));
  Eigen::Map<RowMatrix<T>>(data, m.rows(), m.cols()) = m.derived();
}

// Adds the vertex and face matrices of a mesh. `prefix` selects V/F or <prefix>.V/F.
template <class Vertices, class Faces>
void add_mesh(Writer& out,
              const Eigen::DenseBase<Vertices>& vertices,
              const Eigen::DenseBase<Faces>& faces,
              std::string_view prefix = {}) {
  static_assert(std::is_same_v<typename Vertices::Scalar, double>,
                "gsp::add_mesh: vertices must have scalar type double");
  static_assert(std::is_same_v<typename Faces::Scalar, int32_t>,
                "gsp::add_mesh: faces must have scalar type int32_t");
  const std::string vertex_name = prefix.empty() ? "V" : std::string(prefix) + ".V";
  const std::string face_name = prefix.empty() ? "F" : std::string(prefix) + ".F";
  add(out, vertex_name, vertices);
  add(out, face_name, faces);
}

}  // namespace gsp
