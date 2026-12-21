#include "signature_internal.h"

#include <algorithm>
#include <cmath>
#include <iomanip>
#include <limits>
#include <locale>
#include <sstream>

#ifndef GSP_CORE_VERSION
  #define GSP_CORE_VERSION "unknown"
#endif

namespace gsp {
namespace {

std::string_view view_of(const char* text) {
  return text == nullptr ? std::string_view{} : std::string_view{text};
}

Param make_param(ParamDirection direction, ParamKind kind, const char* name, DType dtype) {
  Param param;
  param.direction = direction;
  param.kind = kind;
  param.name = name;
  param.dtype = dtype;
  param.finite = (kind == ParamKind::Array || kind == ParamKind::Scalar) &&
                 (dtype == DType::F64 || dtype == DType::F32);
  return param;
}

std::string_view kind_name(ParamKind kind) {
  switch (kind) {
    case ParamKind::Array:
      return "array";
    case ParamKind::Scalar:
      return "scalar";
    case ParamKind::String:
      return "string";
    case ParamKind::Ragged:
      return "ragged";
    case ParamKind::Mesh:
      return "mesh";
  }
  return "array";
}

std::string_view dtype_name(DType dtype) {
  switch (dtype) {
    case DType::F64:
      return "f64";
    case DType::I32:
      return "i32";
    case DType::U8:
      return "u8";
    case DType::I64:
      return "i64";
    case DType::F32:
      return "f32";
  }
  return "unknown";
}

std::string_view geometry_name(ParamGeometry geometry) {
  switch (geometry) {
    case ParamGeometry::Points:
      return "points";
    case ParamGeometry::Vectors:
      return "vectors";
    case ParamGeometry::Transform:
      return "transform";
    case ParamGeometry::None:
      return {};
  }
  return {};
}

size_t valid_utf8_sequence(std::string_view text, size_t offset) {
  const auto byte = [text](size_t index) { return static_cast<unsigned char>(text[index]); };
  const auto tail = [text, byte](size_t index) {
    return index < text.size() && (byte(index) & 0xC0) == 0x80;
  };
  const unsigned char first = byte(offset);
  if (first >= 0xC2 && first <= 0xDF) {
    return tail(offset + 1) ? 2 : 0;
  }
  if (first >= 0xE0 && first <= 0xEF && tail(offset + 1) && tail(offset + 2)) {
    const bool overlong = first == 0xE0 && byte(offset + 1) < 0xA0;
    const bool surrogate = first == 0xED && byte(offset + 1) > 0x9F;
    return overlong || surrogate ? 0 : 3;
  }
  if (first >= 0xF0 && first <= 0xF4 && tail(offset + 1) && tail(offset + 2) &&
      tail(offset + 3)) {
    const bool overlong = first == 0xF0 && byte(offset + 1) < 0x90;
    const bool too_large = first == 0xF4 && byte(offset + 1) > 0x8F;
    return overlong || too_large ? 0 : 4;
  }
  return 0;
}

// Returns true if the text is valid UTF-8.
bool is_utf8(std::string_view text) {
  for (size_t i = 0; i < text.size();) {
    if (static_cast<unsigned char>(text[i]) < 0x80) {
      ++i;
      continue;
    }
    const size_t length = valid_utf8_sequence(text, i);
    if (length == 0) {
      return false;
    }
    i += length;
  }
  return true;
}

std::string json_string(std::string_view text) {
  std::string result;
  result.reserve(text.size() + 2);
  result.push_back('"');
  for (size_t i = 0; i < text.size();) {
    const unsigned char byte = static_cast<unsigned char>(text[i]);
    if (byte >= 0x80) {
      const size_t length = valid_utf8_sequence(text, i);
      if (length > 0) {
        result.append(text.substr(i, length));
        i += length;
      } else {
        constexpr char hex[] = "0123456789abcdef";
        result += "\\u00";
        result.push_back(hex[byte >> 4]);
        result.push_back(hex[byte & 0x0f]);
        ++i;
      }
      continue;
    }
    switch (byte) {
      case '"':
        result += "\\\"";
        break;
      case '\\':
        result += "\\\\";
        break;
      case '\b':
        result += "\\b";
        break;
      case '\f':
        result += "\\f";
        break;
      case '\n':
        result += "\\n";
        break;
      case '\r':
        result += "\\r";
        break;
      case '\t':
        result += "\\t";
        break;
      default:
        if (byte < 0x20) {
          constexpr char hex[] = "0123456789abcdef";
          result += "\\u00";
          result.push_back(hex[byte >> 4]);
          result.push_back(hex[byte & 0x0f]);
        } else {
          result.push_back(static_cast<char>(byte));
        }
        break;
    }
    ++i;
  }
  result.push_back('"');
  return result;
}

std::vector<size_t> effective_columns(const Param& param) {
  if (param.kind == ParamKind::Array) {
    return {param.column_counts.begin(), param.column_counts.end()};
  }
  if (param.kind == ParamKind::Mesh) {
    return param.column_counts.empty()
               ? std::vector<size_t>{3, 4}
               : std::vector<size_t>{param.column_counts.begin(), param.column_counts.end()};
  }
  return {1};
}

std::string number_json(double value) {
  std::ostringstream text;
  text.imbue(std::locale::classic());
  text << std::setprecision(std::numeric_limits<double>::max_digits10) << value;
  return text.str();
}

std::string range_bound_json(const RangeBound& bound) {
  return std::visit([](auto value) {
    using T = decltype(value);
    if constexpr (std::is_same_v<T, double>) {
      return number_json(value);
    } else {
      return std::to_string(value);
    }
  }, bound);
}

int compare_signed_unsigned(int64_t signed_value, uint64_t unsigned_value) {
  if (signed_value < 0) {
    return -1;
  }
  const uint64_t converted = static_cast<uint64_t>(signed_value);
  return converted < unsigned_value ? -1 : converted > unsigned_value ? 1 : 0;
}

int compare_signed_double(int64_t integer, double floating) {
  const double limit = std::ldexp(1.0, 63);
  if (floating >= limit) {
    return -1;
  }
  if (floating < -limit) {
    return 1;
  }
  double whole = 0.0;
  const double fraction = std::modf(floating, &whole);
  const int64_t whole_integer = static_cast<int64_t>(whole);
  if (integer < whole_integer) {
    return -1;
  }
  if (integer > whole_integer) {
    return 1;
  }
  return fraction > 0.0 ? -1 : fraction < 0.0 ? 1 : 0;
}

int compare_unsigned_double(uint64_t integer, double floating) {
  if (floating < 0.0) {
    return 1;
  }
  if (floating >= std::ldexp(1.0, 64)) {
    return -1;
  }
  double whole = 0.0;
  const double fraction = std::modf(floating, &whole);
  const uint64_t whole_integer = static_cast<uint64_t>(whole);
  if (integer < whole_integer) {
    return -1;
  }
  if (integer > whole_integer) {
    return 1;
  }
  return fraction > 0.0 ? -1 : fraction < 0.0 ? 1 : 0;
}

int compare_values(int64_t left, int64_t right) {
  return left < right ? -1 : left > right ? 1 : 0;
}

int compare_values(uint64_t left, uint64_t right) {
  return left < right ? -1 : left > right ? 1 : 0;
}

int compare_values(double left, double right) {
  return left < right ? -1 : left > right ? 1 : 0;
}

int compare_values(int64_t left, uint64_t right) {
  return compare_signed_unsigned(left, right);
}

int compare_values(uint64_t left, int64_t right) {
  return -compare_signed_unsigned(right, left);
}

int compare_values(int64_t left, double right) {
  return compare_signed_double(left, right);
}

int compare_values(double left, int64_t right) {
  return -compare_signed_double(right, left);
}

int compare_values(uint64_t left, double right) {
  return compare_unsigned_double(left, right);
}

int compare_values(double left, uint64_t right) {
  return -compare_unsigned_double(right, left);
}

int compare_bounds(const RangeBound& left, const RangeBound& right) {
  return std::visit([](auto a, auto b) { return compare_values(a, b); }, left, right);
}

bool is_finite_bound(const RangeBound& bound) {
  return std::visit([](auto value) {
    using T = decltype(value);
    if constexpr (std::is_same_v<T, double>) {
      return std::isfinite(value);
    } else {
      // An else branch: MSVC warns about unreachable code (C4702) after a return.
      return true;
    }
  }, bound);
}

bool integer_bound_fits_dtype(const RangeBound& bound, DType dtype) {
  if (std::holds_alternative<double>(bound)) {
    return false;
  }
  RangeBound minimum;
  RangeBound maximum;
  switch (dtype) {
    case DType::I32:
      minimum = static_cast<int64_t>(std::numeric_limits<int32_t>::min());
      maximum = static_cast<int64_t>(std::numeric_limits<int32_t>::max());
      break;
    case DType::I64:
      minimum = static_cast<int64_t>(std::numeric_limits<int64_t>::min());
      maximum = static_cast<int64_t>(std::numeric_limits<int64_t>::max());
      break;
    case DType::U8:
      minimum = uint64_t{0};
      maximum = uint64_t{255};
      break;
    default:
      return true;
  }
  return compare_bounds(bound, minimum) >= 0 && compare_bounds(bound, maximum) <= 0;
}

bool f32_bound_fits_dtype(const RangeBound& bound) {
  const RangeBound minimum{static_cast<double>(std::numeric_limits<float>::lowest())};
  const RangeBound maximum{static_cast<double>(std::numeric_limits<float>::max())};
  return compare_bounds(bound, minimum) >= 0 && compare_bounds(bound, maximum) <= 0;
}

std::string declaration_fault(std::string_view function, std::string_view fault) {
  return "function " + json_string(function) + " has a declaration fault: " +
         std::string(fault);
}

std::string physical_name(std::string_view base, std::string_view suffix) {
  return std::string(base) + "." + std::string(suffix);
}

std::string mesh_physical_name(std::string_view prefix, std::string_view suffix) {
  return prefix.empty() ? std::string(suffix) : physical_name(prefix, suffix);
}

void append_slots(detail::Signature& signature,
                  bool input_side,
                  const std::vector<Param>& params,
                  std::string_view function,
                  std::vector<std::string>& faults) {
  auto& slots = input_side ? signature.input_slots : signature.output_slots;
  auto& by_name = input_side ? signature.input_by_name : signature.output_by_name;
  for (size_t parameter_index = 0; parameter_index < params.size(); ++parameter_index) {
    const Param& param = params[parameter_index];
    const std::string_view name = view_of(param.name);
    std::vector<std::pair<std::string, detail::ArrayRole>> names;
    switch (param.kind) {
      case ParamKind::Array:
      case ParamKind::Scalar:
      case ParamKind::String:
        names.emplace_back(std::string(name), detail::ArrayRole::Single);
        break;
      case ParamKind::Ragged:
        names.emplace_back(physical_name(name, "values"), detail::ArrayRole::RaggedValues);
        names.emplace_back(physical_name(name, "offsets"), detail::ArrayRole::RaggedOffsets);
        break;
      case ParamKind::Mesh:
        names.emplace_back(mesh_physical_name(name, "V"), detail::ArrayRole::MeshVertices);
        names.emplace_back(mesh_physical_name(name, "F"), detail::ArrayRole::MeshFaces);
        break;
    }
    // A list of integer lists with an empty name would have the arrays ".values" and
    // ".offsets". Only a mesh can have an empty name: its arrays are then "V" and "F".
    const bool no_name = name.empty() && param.kind != ParamKind::Mesh;
    for (auto& [array_name, role] : names) {
      if (no_name || array_name.empty() || array_name.size() > 255 ||
          array_name.starts_with("__")) {
        faults.push_back(declaration_fault(function, "array name is empty, too long, or starts with __"));
      } else if (!is_utf8(array_name)) {
        // gsp.describe gives each name in a JSON text, which is UTF-8.
        faults.push_back(declaration_fault(function, "array name is not valid UTF-8"));
      }
      const size_t slot_index = slots.size();
      if (!by_name.emplace(array_name, slot_index).second) {
        faults.push_back(declaration_fault(function, "two declarations use array " +
                                                             json_string(array_name)));
      }
      slots.push_back({std::move(array_name), parameter_index, role, {}, {}});
    }
  }
}

bool is_index_dtype(DType dtype) {
  return dtype == DType::I32 || dtype == DType::I64;
}

void resolve_references(detail::Signature& signature,
                        bool input_side,
                        std::string_view function,
                        std::vector<std::string>& faults) {
  auto& source_slots = input_side ? signature.input_slots : signature.output_slots;
  for (detail::ArraySlot& slot : source_slots) {
    const Param& param = (input_side ? signature.inputs : signature.outputs)[slot.parameter];
    if (param.kind == ParamKind::Mesh && slot.role == detail::ArrayRole::MeshFaces) {
      const std::string vertex_name = mesh_physical_name(view_of(param.name), "V");
      if (input_side) {
        const auto target = signature.input_by_name.find(vertex_name);
        if (target != signature.input_by_name.end()) {
          slot.index_target = detail::ArrayTarget{true, target->second};
        }
      } else {
        const auto target = signature.output_by_name.find(vertex_name);
        if (target != signature.output_by_name.end()) {
          slot.index_target = detail::ArrayTarget{false, target->second};
        }
      }
      continue;
    }
    const bool array = param.kind == ParamKind::Array;
    const bool ragged = param.kind == ParamKind::Ragged;
    if (!array && !ragged) {
      continue;
    }
    const auto resolve = [&](const char* ref, bool requested, bool row_relation) {
      if (!requested) {
        return std::optional<detail::ArrayTarget>{};
      }
      const std::string_view reference = view_of(ref);
      auto target = signature.input_by_name.find(std::string(reference));
      bool target_input = true;
      size_t target_index = 0;
      if (input_side) {
        if (target != signature.input_by_name.end()) {
          target_index = target->second;
        } else {
          faults.push_back(declaration_fault(function,
              std::string(row_relation ? "rows_of" : "index_of") + " does not name a second input array"));
          return std::optional<detail::ArrayTarget>{};
        }
      } else if (target != signature.input_by_name.end()) {
        target_index = target->second;
      } else {
        target_input = false;
        const auto output_target = signature.output_by_name.find(std::string(reference));
        if (output_target == signature.output_by_name.end()) {
          faults.push_back(declaration_fault(function,
              std::string(row_relation ? "rows_of" : "index_of") + " does not name a second array"));
          return std::optional<detail::ArrayTarget>{};
        }
        target_index = output_target->second;
      }
      const auto& target_slots = target_input ? signature.input_slots : signature.output_slots;
      const auto& target_params = target_input ? signature.inputs : signature.outputs;
      const detail::ArraySlot& target_slot = target_slots[target_index];
      if (target_slot.parameter == slot.parameter && target_input == input_side) {
        faults.push_back(declaration_fault(function,
            std::string(row_relation ? "rows_of" : "index_of") + " cannot refer to its own array"));
        return std::optional<detail::ArrayTarget>{};
      }
      if (target_params[target_slot.parameter].is_optional) {
        faults.push_back(declaration_fault(function,
            std::string(row_relation ? "rows_of" : "index_of") + " target is optional"));
        return std::optional<detail::ArrayTarget>{};
      }
      return std::optional<detail::ArrayTarget>{detail::ArrayTarget{target_input, target_index}};
    };
    if (array || slot.role == detail::ArrayRole::RaggedOffsets) {
      slot.rows_target = resolve(param.rows_reference, param.rows_reference_requested, true);
    }
    if (array || slot.role == detail::ArrayRole::RaggedValues) {
      slot.index_target = resolve(param.index_reference, param.index_reference_requested, false);
    }
  }
}

std::string columns_json(const Param& param) {
  const std::vector<size_t> columns = effective_columns(param);
  std::string result = "[";
  for (size_t i = 0; i < columns.size(); ++i) {
    result += (i == 0 ? "" : ",") + std::to_string(columns[i]);
  }
  result += "]";
  return result;
}

std::string param_json(const Param& param) {
  std::string dtype = "null";
  if (param.kind != ParamKind::Mesh) {
    DType value = param.dtype;
    if (param.kind == ParamKind::String) {
      value = DType::U8;
    } else if (param.kind == ParamKind::Ragged) {
      value = DType::I32;
    }
    dtype = json_string(dtype_name(value));
  }
  std::string rows = "null";
  if (param.kind == ParamKind::Scalar) {
    rows = "1";
  } else if (param.kind == ParamKind::Array && param.row_count.has_value()) {
    rows = std::to_string(*param.row_count);
  }
  std::string rows_of = "null";
  std::string index_of = "null";
  std::string index_none = "null";
  if (param.rows_reference != nullptr) {
    rows_of = json_string(view_of(param.rows_reference));
  }
  if (param.index_reference != nullptr) {
    index_of = json_string(view_of(param.index_reference));
  }
  if (param.index_none.has_value()) {
    index_none = range_bound_json(*param.index_none);
  }
  bool finite = param.finite;
  if (param.kind == ParamKind::String || param.kind == ParamKind::Ragged) {
    finite = false;
  }
  std::string range = "null";
  if (param.range_requested) {
    range = "{\"min\":" +
            (param.range_min ? range_bound_json(*param.range_min) : "null") +
            ",\"max\":" +
            (param.range_max ? range_bound_json(*param.range_max) : "null") +
            ",\"min_exclusive\":" + (param.minimum_exclusive ? "true" : "false") + "}";
  }
  const std::string_view geometry = geometry_name(param.geometry);
  const std::string geometry_json = geometry.empty() ? "null" : json_string(geometry);
  return "{\"name\":" + json_string(view_of(param.name)) + ",\"kind\":" +
         json_string(kind_name(param.kind)) + ",\"dtype\":" + dtype +
         ",\"cols\":" + columns_json(param) + ",\"rows\":" + rows +
         ",\"rows_of\":" + rows_of + ",\"index_of\":" + index_of +
         ",\"index_none\":" + index_none +
         ",\"optional\":" + (param.is_optional ? "true" : "false") +
         ",\"finite\":" + (finite ? "true" : "false") +
         ",\"any_value\":" + (param.finite_modifier_requested ? "true" : "false") +
         ",\"range\":" + range + ",\"geometry\":" + geometry_json + "}";
}

std::string params_json(const std::vector<Param>& params) {
  std::string result = "[";
  for (size_t i = 0; i < params.size(); ++i) {
    result += (i == 0 ? "" : ",") + param_json(params[i]);
  }
  result += "]";
  return result;
}

}

Param Param::cols(uint32_t a) const {
  Param result = *this;
  result.column_counts = {a};
  result.columns_requested = true;
  return result;
}

Param Param::cols(uint32_t a, uint32_t b) const {
  Param result = *this;
  result.column_counts = {a, b};
  result.columns_requested = true;
  return result;
}

Param Param::cols(uint32_t a, uint32_t b, uint32_t c) const {
  Param result = *this;
  result.column_counts = {a, b, c};
  result.columns_requested = true;
  return result;
}

Param Param::cols(uint32_t a, uint32_t b, uint32_t c, uint32_t d) const {
  Param result = *this;
  result.column_counts = {a, b, c, d};
  result.columns_requested = true;
  return result;
}

Param Param::rows(uint64_t count) const {
  Param result = *this;
  result.row_count = count;
  result.rows_requested = true;
  return result;
}

Param Param::shape(uint64_t row_count_value, uint32_t column_count) const {
  return rows(row_count_value).cols(column_count);
}

Param Param::range(double minimum, double maximum) const {
  return range_bounds(RangeBound{minimum}, RangeBound{maximum});
}

Param Param::range_bounds(RangeBound minimum, RangeBound maximum) const {
  Param result = *this;
  result.range_min = std::move(minimum);
  result.range_max = std::move(maximum);
  result.range_requested = true;
  result.minimum_exclusive = false;
  return result;
}

Param Param::greater_than(double minimum) const {
  Param result = *this;
  result.range_min = RangeBound{minimum};
  result.range_requested = true;
  result.minimum_exclusive = true;
  return result;
}

Param Param::rows_of(const char* array_name) const {
  Param result = *this;
  result.rows_reference = array_name;
  result.rows_reference_requested = true;
  return result;
}

Param Param::index_of(const char* array_name) const {
  Param result = *this;
  result.index_reference = array_name;
  result.index_reference_requested = true;
  return result;
}

Param Param::or_none_bounds(RangeBound value) const {
  Param result = *this;
  result.index_none = std::move(value);
  return result;
}

Param Param::optional() const {
  Param result = *this;
  result.is_optional = true;
  return result;
}

Param Param::any_value() const {
  Param result = *this;
  result.finite = false;
  result.finite_modifier_requested = true;
  return result;
}

Param Param::triangles() const {
  Param result = *this;
  result.triangles_modifier_requested = true;
  result.column_counts = {3};
  return result;
}

Param Param::quads() const {
  Param result = *this;
  result.quads_modifier_requested = true;
  result.column_counts = {4};
  return result;
}

Param input(const char* name, DType dtype) {
  return make_param(ParamDirection::Input, ParamKind::Array, name, dtype);
}

Param output(const char* name, DType dtype) {
  return make_param(ParamDirection::Output, ParamKind::Array, name, dtype);
}

Param input_scalar(const char* name, DType dtype) {
  return make_param(ParamDirection::Input, ParamKind::Scalar, name, dtype);
}

Param output_scalar(const char* name, DType dtype) {
  return make_param(ParamDirection::Output, ParamKind::Scalar, name, dtype);
}

Param input_bool(const char* name) {
  return make_param(ParamDirection::Input, ParamKind::Scalar, name, DType::U8);
}

Param output_bool(const char* name) {
  return make_param(ParamDirection::Output, ParamKind::Scalar, name, DType::U8);
}

Param input_string(const char* name) {
  return make_param(ParamDirection::Input, ParamKind::String, name, DType::U8);
}

Param output_string(const char* name) {
  return make_param(ParamDirection::Output, ParamKind::String, name, DType::U8);
}

Param input_ragged(const char* name) {
  return make_param(ParamDirection::Input, ParamKind::Ragged, name, DType::I32);
}

Param output_ragged(const char* name) {
  return make_param(ParamDirection::Output, ParamKind::Ragged, name, DType::I32);
}

Param input_points(const char* name) {
  Param param = input(name, DType::F64).cols(3);
  param.geometry = ParamGeometry::Points;
  return param;
}

Param output_points(const char* name) {
  Param param = output(name, DType::F64).cols(3);
  param.geometry = ParamGeometry::Points;
  return param;
}

Param input_vectors(const char* name) {
  Param param = input(name, DType::F64).cols(3);
  param.geometry = ParamGeometry::Vectors;
  return param;
}

Param output_vectors(const char* name) {
  Param param = output(name, DType::F64).cols(3);
  param.geometry = ParamGeometry::Vectors;
  return param;
}

Param input_transform(const char* name) {
  Param param = input(name, DType::F64).shape(4, 4);
  param.geometry = ParamGeometry::Transform;
  return param;
}

Param output_transform(const char* name) {
  Param param = output(name, DType::F64).shape(4, 4);
  param.geometry = ParamGeometry::Transform;
  return param;
}

Param input_mesh(const char* prefix) {
  Param param = make_param(ParamDirection::Input, ParamKind::Mesh, prefix, DType::I32);
  param.column_counts = {3, 4};
  param.finite = true;
  return param;
}

Param output_mesh(const char* prefix) {
  Param param = make_param(ParamDirection::Output, ParamKind::Mesh, prefix, DType::I32);
  param.column_counts = {3, 4};
  param.finite = true;
  return param;
}

namespace detail {

std::vector<std::string> compile_signature(std::string_view function,
                                           std::vector<Param> parameters,
                                           Signature& signature) {
  std::vector<std::string> faults;
  for (Param& param : parameters) {
    auto& target = param.direction == ParamDirection::Input ? signature.inputs : signature.outputs;
    target.push_back(std::move(param));
  }

  const auto check_params = [&](const std::vector<Param>& params) {
    for (const Param& param : params) {
      const std::string_view kind = kind_name(param.kind);
      const bool array = param.kind == ParamKind::Array;
      const bool mesh = param.kind == ParamKind::Mesh;
      const bool finite_kind = (param.kind == ParamKind::Array || param.kind == ParamKind::Scalar) &&
                               (param.dtype == DType::F64 || param.dtype == DType::F32);
      const bool integer_scalar_input =
          param.direction == ParamDirection::Input && param.kind == ParamKind::Scalar &&
          (param.dtype == DType::I32 || param.dtype == DType::I64);
      if (param.columns_requested && !array) {
        faults.push_back(declaration_fault(function, "cols property does not apply to " + std::string(kind)));
      }
      if (param.rows_requested && !array) {
        faults.push_back(declaration_fault(function, "rows property does not apply to " + std::string(kind)));
      }
      const bool row_relation_kind = array || param.kind == ParamKind::Ragged;
      if ((param.rows_reference_requested || param.index_reference_requested) &&
          !row_relation_kind) {
        faults.push_back(declaration_fault(function, "rows_of or index_of property does not apply to " +
                                                             std::string(kind)));
      }
      if (param.range_requested && param.kind != ParamKind::Array &&
          param.kind != ParamKind::Scalar) {
        faults.push_back(declaration_fault(function, "range property does not apply to " +
                                                             std::string(kind)));
      }
      if (param.range_requested &&
          ((!param.range_min && !param.range_max) ||
           (param.range_min && !is_finite_bound(*param.range_min)) ||
           (param.range_max && !is_finite_bound(*param.range_max)) ||
           (param.range_min && param.range_max &&
            (compare_bounds(*param.range_min, *param.range_max) > 0 ||
             (param.minimum_exclusive &&
              compare_bounds(*param.range_min, *param.range_max) == 0))))) {
        faults.push_back(declaration_fault(function, "range has invalid bounds"));
      }
      if (param.minimum_exclusive && !param.range_min) {
        faults.push_back(declaration_fault(function, "greater_than has no minimum"));
      }
      if (param.minimum_exclusive &&
          (!(param.kind == ParamKind::Array || param.kind == ParamKind::Scalar) ||
           !(param.dtype == DType::F64 || param.dtype == DType::F32))) {
        faults.push_back(declaration_fault(function,
                                            "greater_than requires a floating-point array or scalar"));
      }
      const bool integer_value_kind = param.kind == ParamKind::Array ||
                                      param.kind == ParamKind::Scalar;
      if (param.range_requested && integer_value_kind &&
          (param.dtype == DType::I32 || param.dtype == DType::I64 || param.dtype == DType::U8) &&
          ((param.range_min && !integer_bound_fits_dtype(*param.range_min, param.dtype)) ||
           (param.range_max && !integer_bound_fits_dtype(*param.range_max, param.dtype)))) {
        faults.push_back(declaration_fault(function,
                                            "integer range bounds must use integer values within the dtype range"));
      }
      const bool floating_value_dtype = param.dtype == DType::F32 || param.dtype == DType::F64;
      const bool has_non_floating_range_bound =
          (param.range_min && !std::holds_alternative<double>(*param.range_min)) ||
          (param.range_max && !std::holds_alternative<double>(*param.range_max));
      if (param.range_requested && integer_value_kind && floating_value_dtype &&
          has_non_floating_range_bound) {
        faults.push_back(declaration_fault(function,
                                            "floating-point range bounds must use floating-point values"));
      } else if (param.range_requested && integer_value_kind && param.dtype == DType::F32 &&
                 ((param.range_min && !f32_bound_fits_dtype(*param.range_min)) ||
                  (param.range_max && !f32_bound_fits_dtype(*param.range_max)))) {
        faults.push_back(declaration_fault(function,
                                            "range bounds must be within the f32 dtype range"));
      }
      if (param.finite_modifier_requested && !finite_kind && !mesh &&
          !integer_scalar_input) {
        faults.push_back(declaration_fault(function, "any_value property does not apply to " +
                                                             std::string(kind) + " with this dtype"));
      }
      if (integer_scalar_input && param.range_requested && param.finite_modifier_requested) {
        faults.push_back(declaration_fault(
            function, "integer scalar input " + json_string(view_of(param.name)) +
                          " cannot use both .range() and .any_value()"));
      } else if (integer_scalar_input && !param.range_requested &&
                 !param.finite_modifier_requested) {
        faults.push_back(declaration_fault(
            function, "integer scalar input " + json_string(view_of(param.name)) +
                          " needs a declaration: add .range(min, max) for a size or a count, or "
                          ".any_value() if each value of the dtype is valid, for example a seed"));
      }
      if (param.triangles_modifier_requested && !mesh) {
        faults.push_back(declaration_fault(function, "triangles property does not apply to " +
                                                             std::string(kind)));
      }
      if (param.triangles_modifier_requested &&
          param.column_counts != std::vector<uint32_t>{3}) {
        faults.push_back(declaration_fault(function,
                                            "triangles property requires exactly 3 columns"));
      }
      if (param.quads_modifier_requested && !mesh) {
        faults.push_back(declaration_fault(function, "quads property does not apply to " +
                                                             std::string(kind)));
      }
      if (param.quads_modifier_requested && param.column_counts != std::vector<uint32_t>{4}) {
        faults.push_back(declaration_fault(function,
                                            "quads property requires exactly 4 columns"));
      }
      if (param.triangles_modifier_requested && param.quads_modifier_requested) {
        faults.push_back(declaration_fault(
            function, "triangles and quads properties cannot be combined"));
      }
      if (param.index_reference_requested && array && !is_index_dtype(param.dtype)) {
        faults.push_back(declaration_fault(function, "index_of requires an i32 or i64 array"));
      }
      if (param.index_reference_requested && param.kind == ParamKind::Ragged &&
          param.dtype != DType::I32) {
        faults.push_back(declaration_fault(function, "index_of requires integer lists"));
      }
      if (param.index_none.has_value() && !param.index_reference_requested) {
        faults.push_back(declaration_fault(function, "or_none requires index_of"));
      }
      const bool index_value_kind =
          (array || param.kind == ParamKind::Ragged) &&
          (param.dtype == DType::I32 || param.dtype == DType::I64);
      if (param.index_none.has_value() && !index_value_kind) {
        faults.push_back(declaration_fault(function, "or_none requires i32 or i64 indices"));
      }
      const int64_t* signed_none = param.index_none.has_value()
                                       ? std::get_if<int64_t>(&*param.index_none)
                                       : nullptr;
      if (param.index_none.has_value() &&
          (signed_none == nullptr || *signed_none >= 0)) {
        faults.push_back(declaration_fault(function, "or_none value must be negative"));
      }
      if (param.index_none.has_value() && (array || param.kind == ParamKind::Ragged) &&
          param.dtype == DType::I32 && signed_none != nullptr &&
          *signed_none < std::numeric_limits<int32_t>::min()) {
        faults.push_back(declaration_fault(function, "or_none value must fit the i32 dtype range"));
      }
      if (array && param.columns_requested) {
        if (param.column_counts.empty()) {
          faults.push_back(declaration_fault(function, "cols has no permitted column count"));
        } else if (param.column_counts.size() > 4) {
          faults.push_back(declaration_fault(function, "cols has more than four permitted column counts"));
        } else if (std::find(param.column_counts.begin(), param.column_counts.end(), uint32_t{0}) !=
                   param.column_counts.end()) {
          faults.push_back(declaration_fault(function, "cols contains a zero column count"));
        }
      }
    }
  };
  check_params(signature.inputs);
  check_params(signature.outputs);

  const auto normalize = [](std::vector<Param>& params) {
    for (Param& param : params) {
      if (param.kind == ParamKind::Array && param.columns_requested) {
        std::sort(param.column_counts.begin(), param.column_counts.end());
        param.column_counts.erase(std::unique(param.column_counts.begin(), param.column_counts.end()),
                                  param.column_counts.end());
      }
    }
  };
  normalize(signature.inputs);
  normalize(signature.outputs);

  append_slots(signature, true, signature.inputs, function, faults);
  append_slots(signature, false, signature.outputs, function, faults);
  resolve_references(signature, true, function, faults);
  resolve_references(signature, false, function, faults);
  return faults;
}

std::string describe_functions(
    const std::vector<std::pair<std::string_view, const Signature*>>& functions) {
  std::string result = "{\"core_version\":" + json_string(GSP_CORE_VERSION) + ",\"functions\":[";
  for (size_t i = 0; i < functions.size(); ++i) {
    const auto& [name, signature] = functions[i];
    if (i != 0) {
      result.push_back(',');
    }
    result += "{\"name\":" + json_string(name) + ",\"inputs\":" +
              params_json(signature->inputs) + ",\"outputs\":" +
              params_json(signature->outputs) + "}";
  }
  result += "]}";
  return result;
}

}
}
