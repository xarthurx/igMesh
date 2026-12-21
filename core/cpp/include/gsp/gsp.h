// GeoSharPlus core: the C++ API for native functions.
//
// A native function reads named arrays from a Reader and adds named arrays to a Writer.
// GSP_FUNCTION defines and registers a function. core/SPEC.md is the contract for the
// C ABI and for the bundle format.
#pragma once

#include <cstddef>
#include <cstdint>
#include <memory>
#include <optional>
#include <set>
#include <span>
#include <stdexcept>
#include <string>
#include <string_view>
#include <type_traits>
#include <variant>
#include <vector>

// GSP_API marks the three exported C functions. GspNative.cmake defines GSP_EXPORTS
// when it builds a native library. All other symbols stay hidden.
#if !defined(GSP_EXPORTS)
  #define GSP_API
#elif defined(_WIN32)
  #define GSP_API __declspec(dllexport)
#else
  #define GSP_API __attribute__((visibility("default")))
#endif

namespace gsp {

class Reader;
class Writer;

namespace detail {
struct Signature;
struct WriterAccess;
void attach_signature(Reader& reader, const Signature* signature);
bool validated_mesh(const Reader& reader, std::string_view prefix);
bool validated_ragged(const Reader& reader, std::string_view name);
}

// The value that gsp_abi_version returns.
inline constexpr int32_t kAbiVersion = 2;
// The format version in the header of a bundle.
inline constexpr uint32_t kBundleFormat = 1;

// The element type of an array.
enum class DType : uint32_t { F64 = 1, I32 = 2, U8 = 3, I64 = 4, F32 = 5 };

inline constexpr DType f64 = DType::F64;
inline constexpr DType i32 = DType::I32;
inline constexpr DType u8 = DType::U8;
inline constexpr DType i64 = DType::I64;
inline constexpr DType f32 = DType::F32;

// The return value of gsp_call.
enum class Status : int32_t {
  Ok = 0,
  FunctionError = 1,
  UnknownFunction = 2,
  BadInput = 3,
  InternalError = 4
};

// Throw gsp::Error from a function to report a problem to the user of the plugin.
// gsp_call then returns Status::FunctionError and the message.
class Error : public std::runtime_error {
 public:
  explicit Error(const std::string& message) : std::runtime_error(message) {}
};

// The Reader throws BadInput for a malformed bundle or an invalid array read. During input
// validation, gsp_call returns Status::BadInput. If a registered function reads an
// undeclared input or a value that disagrees with its signature, gsp_call returns
// Status::InternalError.
class BadInput : public Error {
 public:
  explicit BadInput(const std::string& message) : Error(message) {}
};

// Writer errors are programming faults. The dispatcher reports them as internal errors.
class WriterError : public Error {
 public:
  explicit WriterError(const std::string& message) : Error(message) {}
};

enum class ParamDirection : uint8_t { Input, Output };
enum class ParamKind : uint8_t { Array, Scalar, String, Ragged, Mesh };
enum class ParamGeometry : uint8_t { None, Points, Vectors, Transform };
using RangeBound = std::variant<int64_t, uint64_t, double>;

// A parameter declaration. Names and references point to the supplied string literals.
// The registrar copies the declaration and compiles its physical array slots.
struct Param {
  ParamDirection direction = ParamDirection::Input;
  ParamKind kind = ParamKind::Array;
  ParamGeometry geometry = ParamGeometry::None;
  const char* name = nullptr;
  DType dtype = DType::F64;
  std::vector<uint32_t> column_counts;
  std::optional<uint64_t> row_count;
  std::optional<RangeBound> range_min;
  std::optional<RangeBound> range_max;
  const char* rows_reference = nullptr;
  const char* index_reference = nullptr;
  std::optional<RangeBound> index_none;
  bool is_optional = false;
  bool finite = false;
  bool columns_requested = false;
  bool rows_requested = false;
  bool range_requested = false;
  bool minimum_exclusive = false;
  bool rows_reference_requested = false;
  bool index_reference_requested = false;
  bool finite_modifier_requested = false;
  bool triangles_modifier_requested = false;
  bool quads_modifier_requested = false;

  Param cols(uint32_t a) const;
  Param cols(uint32_t a, uint32_t b) const;
  Param cols(uint32_t a, uint32_t b, uint32_t c) const;
  Param cols(uint32_t a, uint32_t b, uint32_t c, uint32_t d) const;
  Param rows(uint64_t count) const;
  Param shape(uint64_t row_count, uint32_t column_count) const;
  Param range(double minimum, double maximum) const;
  template <class Minimum, class Maximum,
            std::enable_if_t<std::is_integral_v<Minimum> && std::is_integral_v<Maximum> &&
                                 (sizeof(Minimum) <= sizeof(uint64_t)) &&
                                 (sizeof(Maximum) <= sizeof(uint64_t)),
                             int> = 0>
  Param range(Minimum minimum, Maximum maximum) const {
    return range_bounds(make_range_bound(minimum), make_range_bound(maximum));
  }
  Param greater_than(double minimum) const;
  Param rows_of(const char* array_name) const;
  Param index_of(const char* array_name) const;
  template <class Value,
            std::enable_if_t<std::is_integral_v<Value> &&
                                 (sizeof(Value) <= sizeof(uint64_t)),
                             int> = 0>
  Param or_none(Value value) const {
    return or_none_bounds(make_range_bound(value));
  }
  Param optional() const;
  Param any_value() const;
  Param triangles() const;
  Param quads() const;

 private:
  Param range_bounds(RangeBound minimum, RangeBound maximum) const;
  Param or_none_bounds(RangeBound value) const;

  template <class T>
  static RangeBound make_range_bound(T value) {
    if constexpr (std::is_signed_v<T>) {
      return static_cast<int64_t>(value);
    } else {
      return static_cast<uint64_t>(value);
    }
  }
};

Param input(const char* name, DType dtype);
Param output(const char* name, DType dtype);
Param input_scalar(const char* name, DType dtype);
Param output_scalar(const char* name, DType dtype);
Param input_bool(const char* name);
Param output_bool(const char* name);
Param input_string(const char* name);
Param output_string(const char* name);
Param input_ragged(const char* name);
Param output_ragged(const char* name);
Param input_points(const char* name);
Param output_points(const char* name);
Param input_vectors(const char* name);
Param output_vectors(const char* name);
Param input_transform(const char* name);
Param output_transform(const char* name);
Param input_mesh(const char* prefix = "");
Param output_mesh(const char* prefix = "");

namespace detail {

// Maps an element type to its DType. Other types have no definition.
template <class T>
struct DTypeOf;
template <>
struct DTypeOf<double> {
  static constexpr DType value = DType::F64;
};
template <>
struct DTypeOf<int32_t> {
  static constexpr DType value = DType::I32;
};
template <>
struct DTypeOf<uint8_t> {
  static constexpr DType value = DType::U8;
};
template <>
struct DTypeOf<int64_t> {
  static constexpr DType value = DType::I64;
};
template <>
struct DTypeOf<float> {
  static constexpr DType value = DType::F32;
};

// True for the types that scalar, scalar_or and add_scalar accept.
template <class T>
inline constexpr bool is_scalar_type =
    std::is_same_v<T, double> || std::is_same_v<T, float> || std::is_same_v<T, int32_t> ||
    std::is_same_v<T, int64_t> || std::is_same_v<T, bool>;

}  // namespace detail

// A read-only view of one input array. It does not own the data. The element order is
// row-major. The view is valid only until the function returns.
template <class T>
struct ArrayView {
  const T* data = nullptr;
  size_t rows = 0;
  size_t cols = 0;

  // The number of elements: rows * cols.
  size_t size() const {
    return rows * cols;
  }
  // The element in row r and column c. The view does not check the indices.
  const T& operator()(size_t r, size_t c) const {
    return data[r * cols + c];
  }
  // Element i in row-major order. The view does not check the index.
  const T& operator[](size_t i) const {
    return data[i];
  }
  // All elements in row-major order.
  std::span<const T> span() const {
    return {data, size()};
  }
  // The cols elements of row r.
  std::span<const T> row(size_t r) const {
    return {data + r * cols, cols};
  }
};

// Reads the arrays of one bundle.
class Reader {
 public:
  // One array with its type as a value. Generic code uses it, for example gsp.echo.
  struct Entry {
    std::string_view name;
    DType dtype = DType::U8;
    size_t rows = 0;
    size_t cols = 0;
    const void* data = nullptr;  // rows * cols elements, 8-byte aligned
  };

  // Validates the bundle as SPEC section 3 specifies. Throws BadInput for a malformed
  // bundle. A len of 0 means that there is no input bundle: the reader then has no
  // entries and does not read data. If data is not 8-byte aligned, the reader copies the
  // bundle. If not, the bundle must stay valid while the reader and its views are in use.
  Reader(const uint8_t* data, uint64_t len);
  Reader(const Reader&) = delete;
  Reader& operator=(const Reader&) = delete;

  bool has(std::string_view name) const;
  // All names in entry order.
  std::vector<std::string> names() const;
  // All arrays in entry order.
  const std::vector<Entry>& entries() const {
    return entries_;
  }

  // Typed access to one array. If cols is 0, the array can have any column count.
  // If not, the array must have this column count. These functions throw BadInput if the
  // array is missing or has a different type or column count.
  ArrayView<double> f64(std::string_view name, size_t cols = 0) const {
    return array<double>(name, cols);
  }
  ArrayView<int32_t> i32(std::string_view name, size_t cols = 0) const {
    return array<int32_t>(name, cols);
  }
  ArrayView<uint8_t> u8(std::string_view name, size_t cols = 0) const {
    return array<uint8_t>(name, cols);
  }
  ArrayView<int64_t> i64(std::string_view name, size_t cols = 0) const {
    return array<int64_t>(name, cols);
  }
  ArrayView<float> f32(std::string_view name, size_t cols = 0) const {
    return array<float>(name, cols);
  }
  // The same access for generic code. T is double, int32_t, uint8_t, int64_t or float.
  template <class T>
  ArrayView<T> array(std::string_view name, size_t cols = 0) const;

  // Reads a 1 x 1 array. T is double, float, int32_t, int64_t or bool. The array must have
  // the same type as T. A bool is a u8 array, and each value that is not 0 is true.
  template <class T>
  T scalar(std::string_view name) const;
  // Returns fallback if the bundle has no array with this name. An array with the wrong
  // type or shape is an error, as it is for scalar.
  template <class T>
  T scalar_or(std::string_view name, T fallback) const;

  // Reads a string: a u8 array with n rows and 1 column.
  std::string str(std::string_view name) const;

  // Reads a list of integer lists from <name>.values and <name>.offsets. Throws BadInput
  // if the offsets do not start with 0, decrease, or do not end with the value count.
  std::vector<std::vector<int32_t>> ragged_i32(std::string_view name) const;

 private:
  const Entry* find(std::string_view name) const;
  const Entry& require(std::string_view name, DType dtype, size_t cols) const;
  const void* scalar_data(std::string_view name, DType dtype) const;

  std::vector<uint64_t> owned_;    // the aligned copy of a bundle that was not aligned
  std::vector<Entry> entries_;     // in entry order
  std::vector<uint32_t> by_name_;  // indices into entries_, sorted by name
  const detail::Signature* signature_ = nullptr;
  bool signature_validated_ = false;

  friend void detail::attach_signature(Reader&, const detail::Signature*);
  friend bool detail::validated_mesh(const Reader&, std::string_view);
  friend bool detail::validated_ragged(const Reader&, std::string_view);
};

// Collects the arrays of the output bundle.
class Writer {
 public:
  // Copy an array into the writer. The data pointer can be NULL if the array has no
  // elements. A name has 1 to 255 bytes. A second array with the same name is a
  // programming error: the writer throws gsp::Error.
  void add_f64(std::string_view name, const double* data, size_t rows, size_t cols) {
    add_raw(name, DType::F64, data, rows, cols);
  }
  void add_i32(std::string_view name, const int32_t* data, size_t rows, size_t cols) {
    add_raw(name, DType::I32, data, rows, cols);
  }
  void add_u8(std::string_view name, const uint8_t* data, size_t rows, size_t cols) {
    add_raw(name, DType::U8, data, rows, cols);
  }
  void add_i64(std::string_view name, const int64_t* data, size_t rows, size_t cols) {
    add_raw(name, DType::I64, data, rows, cols);
  }
  void add_f32(std::string_view name, const float* data, size_t rows, size_t cols) {
    add_raw(name, DType::F32, data, rows, cols);
  }

  // Allocate an array that the writer owns, and return its storage. The storage is filled
  // with zeros and is 8-byte aligned. The pointer stays valid until the writer is
  // destroyed, also after more add and alloc calls.
  double* alloc_f64(std::string_view name, size_t rows, size_t cols) {
    return static_cast<double*>(alloc_raw(name, DType::F64, rows, cols));
  }
  int32_t* alloc_i32(std::string_view name, size_t rows, size_t cols) {
    return static_cast<int32_t*>(alloc_raw(name, DType::I32, rows, cols));
  }
  uint8_t* alloc_u8(std::string_view name, size_t rows, size_t cols) {
    return static_cast<uint8_t*>(alloc_raw(name, DType::U8, rows, cols));
  }
  int64_t* alloc_i64(std::string_view name, size_t rows, size_t cols) {
    return static_cast<int64_t*>(alloc_raw(name, DType::I64, rows, cols));
  }
  float* alloc_f32(std::string_view name, size_t rows, size_t cols) {
    return static_cast<float*>(alloc_raw(name, DType::F32, rows, cols));
  }

  // The same functions for generic code. T is double, int32_t, uint8_t, int64_t or float.
  template <class T>
  void add_array(std::string_view name, const T* data, size_t rows, size_t cols) {
    add_raw(name, detail::DTypeOf<T>::value, data, rows, cols);
  }
  template <class T>
  T* alloc_array(std::string_view name, size_t rows, size_t cols) {
    return static_cast<T*>(alloc_raw(name, detail::DTypeOf<T>::value, rows, cols));
  }
  // The same functions with the type as a value.
  void add_raw(std::string_view name, DType dtype, const void* data, size_t rows, size_t cols);
  void* alloc_raw(std::string_view name, DType dtype, size_t rows, size_t cols);

  // Adds a 1 x 1 array. T is double, float, int32_t, int64_t or bool. A bool is a u8 array.
  template <class T>
  void add_scalar(std::string_view name, T value);
  // Adds a string as a u8 array with n rows and 1 column.
  void add_str(std::string_view name, std::string_view utf8);
  // Adds a list of integer lists as <name>.values and <name>.offsets.
  void add_ragged_i32(std::string_view name, const std::vector<std::vector<int32_t>>& lists);
  // Adds a warning. It replaces NUL, CR, and LF with spaces and invalid UTF-8 with U+FFFD.
  // It truncates text over 1024 bytes at a character boundary and adds "...". If a call adds
  // more than 16 warnings, output keeps the first 15 and uses warning 16 to summarize warnings
  // after warning 15. Only allocation can fail.
  void warn(std::string_view message);

  // Borrow the output descriptors for signature validation. Data remains owned by Writer.
  std::vector<Reader::Entry> descriptors() const;

  // Returns the serialized bundle as SPEC section 3 specifies.
  std::vector<uint8_t> to_bytes() const;
  // The length of the serialized bundle in bytes.
  uint64_t byte_size() const;
  // Writes the serialized bundle to dst. dst must have room for byte_size() bytes.
  void write_to(uint8_t* dst) const noexcept;

 private:
  struct Entry {
    std::string name;
    DType dtype;
    uint64_t rows;
    uint64_t cols;
    uint64_t bytes;
    std::unique_ptr<uint64_t[]> data;  // zero-filled, a whole number of 8-byte words
  };

  std::vector<Entry> entries_;
  std::set<std::string, std::less<>> names_;
  std::vector<std::string> warnings_;
  size_t dropped_warning_count_ = 0;

  void add_raw_core(std::string_view name, DType dtype, const void* data,
                    size_t rows, size_t cols);
  void* alloc_raw_impl(std::string_view name, DType dtype, size_t rows,
                       size_t cols, bool allow_reserved);

  friend struct detail::WriterAccess;
};

namespace detail {
void attach_signature(Reader& reader, const Signature* signature);
bool validated_mesh(const Reader& reader, std::string_view prefix);
bool validated_ragged(const Reader& reader, std::string_view name);
bool declares_input(const Signature& signature, std::string_view name);
std::string undeclared_input_message(const Signature& signature, std::string_view name);
}

// A borrowed view of a triangle or quad mesh. The arrays stay valid until the call ends.
struct MeshView {
  ArrayView<double> V;
  ArrayView<int32_t> F;

  size_t vertex_count() const noexcept {
    return V.rows;
  }
  size_t face_count() const noexcept {
    return F.rows;
  }
  size_t face_size() const noexcept {
    return F.cols;
  }
};

MeshView read_mesh(const Reader& in, std::string_view prefix = {});
void add_mesh(Writer& out, const MeshView& mesh, std::string_view prefix = {});
void add_mesh(Writer& out,
              const double* V,
              size_t vertex_count,
              const int32_t* F,
              size_t face_count,
              size_t face_size,
              std::string_view prefix = {});
void add_mesh(Writer& out,
              const ArrayView<double>& vertices,
              const ArrayView<int32_t>& faces,
              std::string_view prefix = {});

// The signature of a native function.
using Function = void (*)(const Reader& in, Writer& out);
using SignatureFactory = std::vector<Param> (*)();

// Registers a function when the library loads. GSP_FUNCTION creates the registrar. The
// constructor does not throw: the registry records a name that is not valid, is reserved
// or is registered two times as a fault. While a fault exists, each gsp_call fails with
// Status::InternalError and a message that names all faults.
struct Registrar {
  Registrar(const char* name, Function fn, SignatureFactory signature = nullptr) noexcept;
};

template <class T>
ArrayView<T> Reader::array(std::string_view name, size_t cols) const {
  const Entry& entry = require(name, detail::DTypeOf<T>::value, cols);
  return {static_cast<const T*>(entry.data), entry.rows, entry.cols};
}

template <class T>
T Reader::scalar(std::string_view name) const {
  static_assert(detail::is_scalar_type<T>,
                "gsp: a scalar is a double, float, int32_t, int64_t or bool");
  if constexpr (std::is_same_v<T, bool>) {
    return *static_cast<const uint8_t*>(scalar_data(name, DType::U8)) != 0;
  } else {
    return *static_cast<const T*>(scalar_data(name, detail::DTypeOf<T>::value));
  }
}

template <class T>
T Reader::scalar_or(std::string_view name, T fallback) const {
  return has(name) ? scalar<T>(name) : fallback;
}

template <class T>
void Writer::add_scalar(std::string_view name, T value) {
  static_assert(detail::is_scalar_type<T>,
                "gsp: a scalar is a double, float, int32_t, int64_t or bool. Cast the value.");
  if constexpr (std::is_same_v<T, bool>) {
    const uint8_t byte = static_cast<uint8_t>(value);
    add_raw(name, DType::U8, &byte, 1, 1);
  } else {
    add_raw(name, detail::DTypeOf<T>::value, &value, 1, 1);
  }
}

}  // namespace gsp

#define GSP_DETAIL_JOIN2(A, B) A##B
#define GSP_DETAIL_JOIN(A, B) GSP_DETAIL_JOIN2(A, B)
#define GSP_DETAIL_FUNCTION(NAME, IN, OUT, ID, ...)                                         \
  static void GSP_DETAIL_JOIN(gsp_function_, ID)(const ::gsp::Reader&, ::gsp::Writer&);     \
  [[maybe_unused]] static const ::gsp::Registrar GSP_DETAIL_JOIN(gsp_registrar_, ID){       \
      NAME, &GSP_DETAIL_JOIN(gsp_function_, ID),                                            \
      []() -> std::vector<::gsp::Param> { return {__VA_ARGS__}; }};                         \
  static void GSP_DETAIL_JOIN(gsp_function_, ID)([[maybe_unused]] const ::gsp::Reader& IN,  \
                                                 [[maybe_unused]] ::gsp::Writer& OUT)

// Defines a native function and registers it with the name NAME. IN is the name of the
// const gsp::Reader& parameter. OUT is the name of the gsp::Writer& parameter.
//
//   GSP_FUNCTION("example.mesh_centroid", in, out,
//                gsp::input_points("V"),
//                gsp::output_scalar("area", gsp::f64)) {
//     const auto V = in.f64("V", 3);
//     ...
//     out.add_scalar("area", area);
//   }
//
// A name matches [a-z0-9_]+(\.[a-z0-9_]+)+. The prefix "gsp." is reserved for the core.
#define GSP_FUNCTION(NAME, IN, OUT, ...)                                                   \
  GSP_DETAIL_FUNCTION(NAME, IN, OUT, __COUNTER__, __VA_ARGS__)

// The C ABI. A native library exports these three functions and no other symbol.
// No C++ exception leaves these functions.
extern "C" {

// Returns 2.
GSP_API int32_t gsp_abi_version(void) noexcept;

// Calls the function with the name `name`. `in` is the input bundle. `in` can be NULL if
// in_len is 0. The call puts a buffer in *out and its length in *out_len: the output
// bundle for status 0, and a UTF-8 message for the other status values. Give each
// non-NULL *out to gsp_free exactly one time. It is safe to call from many threads.
GSP_API int32_t gsp_call(const char* name,
                         const uint8_t* in,
                         uint64_t in_len,
                         uint8_t** out,
                         uint64_t* out_len) noexcept;

// Releases a buffer that gsp_call returned. Accepts NULL.
GSP_API void gsp_free(uint8_t* buffer) noexcept;

}  // extern "C"
