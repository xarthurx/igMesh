// GeoSharPlus core: the validation of a call against the signature of its function.
// core/SPEC.md section 6 is the contract for this file.
#include "signature_internal.h"

#include <algorithm>
#include <bit>
#include <cmath>
#include <iomanip>
#include <limits>
#include <locale>
#include <sstream>
#include <type_traits>

namespace gsp::detail {
namespace {

std::string quote_text(std::string_view text) {
  return '"' + std::string(text) + '"';
}

std::string dtype_name(DType dtype) {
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

std::string shape(const Reader::Entry& entry) {
  return std::to_string(entry.rows) + " x " + std::to_string(entry.cols);
}

std::string number_text(double value) {
  if (std::isnan(value)) {
    return "nan";
  }
  if (std::isinf(value)) {
    return std::signbit(value) ? "-inf" : "inf";
  }
  std::ostringstream text;
  text.imbue(std::locale::classic());
  text << std::setprecision(std::numeric_limits<double>::max_digits10) << value;
  return text.str();
}

template <class T>
std::string number_text(T value) {
  if constexpr (std::is_floating_point_v<T>) {
    return number_text(static_cast<double>(value));
  } else {
    return std::to_string(value);
  }
}

std::string names_text(const std::vector<Reader::Entry>& entries, std::string_view side) {
  if (entries.empty()) {
    return "the " + std::string(side) + " has no arrays";
  }
  std::string result = "the " + std::string(side) + " has ";
  for (size_t i = 0; i < entries.size(); ++i) {
    result += (i == 0 ? "" : ", ") + quote_text(entries[i].name);
  }
  return result;
}

std::string declared_names_text(const std::vector<ArraySlot>& slots) {
  if (slots.empty()) {
    return "no arrays";
  }
  std::string result;
  for (size_t i = 0; i < slots.size(); ++i) {
    result += (i == 0 ? "" : ", ") + quote_text(slots[i].name);
  }
  return result;
}

std::vector<size_t> parameter_slots(const std::vector<ArraySlot>& slots, size_t parameter) {
  std::vector<size_t> result;
  for (size_t i = 0; i < slots.size(); ++i) {
    if (slots[i].parameter == parameter) {
      result.push_back(i);
    }
  }
  return result;
}

DType expected_dtype(const Param& param, ArrayRole role) {
  switch (role) {
    case ArrayRole::Single:
      if (param.kind == ParamKind::String) {
        return DType::U8;
      }
      if (param.kind == ParamKind::Ragged) {
        return DType::I32;
      }
      return param.dtype;
    case ArrayRole::RaggedValues:
    case ArrayRole::RaggedOffsets:
    case ArrayRole::MeshFaces:
      return DType::I32;
    case ArrayRole::MeshVertices:
      return DType::F64;
  }
  return DType::F64;
}

std::vector<size_t> expected_columns(const Param& param, ArrayRole role) {
  switch (role) {
    case ArrayRole::Single:
      if (param.kind == ParamKind::Array) {
        return {param.column_counts.begin(), param.column_counts.end()};
      }
      return {1};
    case ArrayRole::RaggedValues:
    case ArrayRole::RaggedOffsets:
    case ArrayRole::MeshVertices:
      return {role == ArrayRole::MeshVertices ? 3u : 1u};
    case ArrayRole::MeshFaces:
      return param.column_counts.empty()
                 ? std::vector<size_t>{3, 4}
                 : std::vector<size_t>{param.column_counts.begin(), param.column_counts.end()};
  }
  return {};
}

std::string column_text(const std::vector<size_t>& columns) {
  if (columns.empty()) {
    return {};
  }
  std::string result;
  for (size_t i = 0; i < columns.size(); ++i) {
    if (i > 0) {
      result += (i + 1 == columns.size() ? " or " : ", ");
    }
    result += std::to_string(columns[i]);
  }
  return result;
}

std::string range_number_text(const RangeBound& bound) {
  return std::visit([](auto value) { return number_text(value); }, bound);
}

std::string range_text(const Param& param) {
  if (param.range_min && param.range_max) {
    if (param.minimum_exclusive) {
      return "greater than " + range_number_text(*param.range_min) + " and at most " +
             range_number_text(*param.range_max);
    }
    if (*param.range_min == *param.range_max) {
      return "equal to " + range_number_text(*param.range_min);
    }
    return "from " + range_number_text(*param.range_min) + " to " +
           range_number_text(*param.range_max);
  }
  if (param.range_min) {
    return std::string(param.minimum_exclusive ? "greater than " : "at least ") +
           range_number_text(*param.range_min);
  }
  return "at most " + range_number_text(*param.range_max);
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

int compare_signed_unsigned(int64_t signed_value, uint64_t unsigned_value) {
  if (signed_value < 0) {
    return -1;
  }
  const uint64_t converted = static_cast<uint64_t>(signed_value);
  return converted < unsigned_value ? -1 : converted > unsigned_value ? 1 : 0;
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

int compare_range_value(int64_t value, int64_t bound) {
  return value < bound ? -1 : value > bound ? 1 : 0;
}

int compare_range_value(int64_t value, uint64_t bound) {
  return compare_signed_unsigned(value, bound);
}

int compare_range_value(int64_t value, double bound) {
  return compare_signed_double(value, bound);
}

int compare_range_value(double value, int64_t bound) {
  return -compare_signed_double(bound, value);
}

int compare_range_value(double value, uint64_t bound) {
  return -compare_unsigned_double(bound, value);
}

int compare_range_value(double value, double bound) {
  return value < bound ? -1 : value > bound ? 1 : 0;
}

template <class T>
int compare_to_range_bound(T value, const RangeBound& bound) {
  if constexpr (std::is_floating_point_v<T>) {
    return std::visit([value](auto range_bound) {
      return compare_range_value(static_cast<double>(value), range_bound);
    }, bound);
  } else {
    return std::visit([value](auto range_bound) {
      return compare_range_value(static_cast<int64_t>(value), range_bound);
    }, bound);
  }
}

template <class T>
bool value_in_range(T value, const Param& param) {
  if constexpr (std::is_floating_point_v<T>) {
    if (!std::isfinite(value)) {
      return !param.finite;
    }
  }
  if (param.range_min) {
    const int comparison = compare_to_range_bound(value, *param.range_min);
    if (comparison < 0 || (comparison == 0 && param.minimum_exclusive)) {
      return false;
    }
  }
  if (param.range_max && compare_to_range_bound(value, *param.range_max) > 0) {
    return false;
  }
  return true;
}

template <class T>
bool check_range(const T* data,
                 size_t count,
                 const Param& param,
                 const std::string& prefix,
                 const Reader::Entry& entry,
                 std::string& failure) {
  for (size_t i = 0; i < count; ++i) {
    if (!value_in_range(data[i], param)) {
      failure = prefix + " has the value " + number_text(data[i]) + " at row " +
                std::to_string(i / entry.cols) + ", column " +
                std::to_string(i % entry.cols) + ", but " +
                std::string(entry.name) + " must be " + range_text(param);
      return false;
    }
  }
  return true;
}

// Returns true if each value is finite. The exponent bits of NaN and of an infinity are
// all 1.
bool all_finite(const double* data, size_t count) {
  constexpr uint64_t exponent = 0x7FF0000000000000ull;
  uint64_t bad = 0;
  for (size_t i = 0; i < count; ++i) {
    bad |= static_cast<uint64_t>((std::bit_cast<uint64_t>(data[i]) & exponent) == exponent);
  }
  return bad == 0;
}

bool all_finite(const float* data, size_t count) {
  constexpr uint32_t exponent = 0x7F800000u;
  uint32_t bad = 0;
  for (size_t i = 0; i < count; ++i) {
    bad |= static_cast<uint32_t>((std::bit_cast<uint32_t>(data[i]) & exponent) == exponent);
  }
  return bad == 0;
}

bool all_row_indices(const int32_t* data,
                     size_t count,
                     uint64_t rows,
                     std::optional<int64_t> index_none) {
  const uint32_t limit = static_cast<uint32_t>(std::min<uint64_t>(rows, uint64_t{1} << 31));
  uint32_t bad = 0;
  if (!index_none.has_value()) {
    for (size_t i = 0; i < count; ++i) {
      bad |= static_cast<uint32_t>(static_cast<uint32_t>(data[i]) >= limit);
    }
    return bad == 0;
  }
  for (size_t i = 0; i < count; ++i) {
    const bool is_none = static_cast<int64_t>(data[i]) == *index_none;
    bad |= static_cast<uint32_t>(!is_none && static_cast<uint32_t>(data[i]) >= limit);
  }
  return bad == 0;
}

bool all_row_indices(const int64_t* data,
                     size_t count,
                     uint64_t rows,
                     std::optional<int64_t> index_none) {
  const uint64_t limit = std::min<uint64_t>(rows, uint64_t{1} << 63);
  uint64_t bad = 0;
  if (!index_none.has_value()) {
    for (size_t i = 0; i < count; ++i) {
      bad |= static_cast<uint64_t>(static_cast<uint64_t>(data[i]) >= limit);
    }
    return bad == 0;
  }
  for (size_t i = 0; i < count; ++i) {
    const bool is_none = data[i] == *index_none;
    bad |= static_cast<uint64_t>(!is_none && static_cast<uint64_t>(data[i]) >= limit);
  }
  return bad == 0;
}

std::string side_name(bool input_side) {
  return input_side ? "input" : "output";
}

bool check_slot(const Signature& signature,
                bool input_side,
                size_t slot_index,
                const Reader::Entry& entry,
                const std::vector<const Reader::Entry*>& input_bindings,
                const std::vector<const Reader::Entry*>& output_bindings,
                std::string& failure) {
  const std::vector<ArraySlot>& slots = input_side ? signature.input_slots : signature.output_slots;
  const std::vector<Param>& params = input_side ? signature.inputs : signature.outputs;
  const ArraySlot& slot = slots[slot_index];
  const Param& param = params[slot.parameter];
  const int64_t* signed_index_none = param.index_none.has_value()
                                         ? std::get_if<int64_t>(&*param.index_none)
                                         : nullptr;
  const std::optional<int64_t> index_none =
      signed_index_none == nullptr ? std::nullopt
                                   : std::optional<int64_t>(*signed_index_none);
  const std::string prefix = side_name(input_side) + " " + quote_text(slot.name);
  const DType dtype = expected_dtype(param, slot.role);
  if (entry.dtype != dtype) {
    failure = prefix + " must have the type " + dtype_name(dtype) + ", but it has the type " +
              dtype_name(entry.dtype);
    return false;
  }
  const std::vector<size_t> columns = expected_columns(param, slot.role);
  if (!columns.empty() && std::find(columns.begin(), columns.end(), entry.cols) == columns.end()) {
    const std::string count = column_text(columns);
    const bool singular = columns.size() == 1 && columns.front() == 1;
    failure = prefix + " must have " + count + (singular ? " column" : " columns") +
              ", but its shape is " + shape(entry);
    return false;
  }
  std::optional<size_t> rows;
  if (param.kind == ParamKind::Scalar) {
    rows = 1;
  } else if (param.kind == ParamKind::Array) {
    rows = param.row_count;
  }
  if (rows.has_value() && entry.rows != *rows) {
    failure = prefix + " must have " + std::to_string(*rows) + (*rows == 1 ? " row" : " rows") +
              ", but its shape is " + shape(entry);
    return false;
  }

  const auto target_entry = [&](const std::optional<ArrayTarget>& target) -> const Reader::Entry* {
    if (!target.has_value()) {
      return nullptr;
    }
    const auto& bindings = target->input ? input_bindings : output_bindings;
    return target->slot < bindings.size() ? bindings[target->slot] : nullptr;
  };
  if (slot.rows_target.has_value()) {
    const Reader::Entry* target = target_entry(slot.rows_target);
    const ArraySlot& target_slot = slot.rows_target->input
                                       ? signature.input_slots[slot.rows_target->slot]
                                       : signature.output_slots[slot.rows_target->slot];
    if (target == nullptr) {
      failure = prefix + " must have one row for each row of " + quote_text(target_slot.name) +
                ", but " + quote_text(target_slot.name) + " is missing";
      return false;
    }
    if (param.kind == ParamKind::Ragged && slot.role == ArrayRole::RaggedOffsets) {
      const uint64_t list_count = entry.rows == 0 ? 0 : entry.rows - 1;
      if (list_count != target->rows) {
        failure = prefix + " must have one list for each row of " +
                  quote_text(target_slot.name) + " (" + std::to_string(target->rows) +
                  " rows), but it has " + std::to_string(list_count) + " lists";
        return false;
      }
    } else if (entry.rows != target->rows) {
      failure = prefix + " must have one row for each row of " + quote_text(target_slot.name) +
                " (" + std::to_string(target->rows) + " rows), but it has " +
                std::to_string(entry.rows) + " rows";
      return false;
    }
  }

  const bool is_mesh_vertices = slot.role == ArrayRole::MeshVertices;
  if (slot.index_target.has_value() &&
      (param.index_reference_requested || slot.role == ArrayRole::MeshFaces)) {
    const Reader::Entry* target = target_entry(slot.index_target);
    const ArraySlot& target_slot = slot.index_target->input
                                       ? signature.input_slots[slot.index_target->slot]
                                       : signature.output_slots[slot.index_target->slot];
    if (target == nullptr) {
      failure = prefix + " has an index, but " + quote_text(target_slot.name) + " is missing";
      return false;
    }
    const uint64_t target_rows = target->rows;
    const size_t index_count = entry.rows * entry.cols;
    if (entry.dtype == DType::I32 &&
        !all_row_indices(static_cast<const int32_t*>(entry.data), index_count, target_rows,
                         index_none)) {
      const auto* data = static_cast<const int32_t*>(entry.data);
      for (size_t i = 0; i < index_count; ++i) {
        const int32_t value = data[i];
        if ((!index_none.has_value() || value != *index_none) &&
            (value < 0 || static_cast<uint64_t>(value) >= target_rows)) {
          failure = prefix + " has the index " + number_text(value) + " at row " +
                    std::to_string(i / entry.cols) + ", column " + std::to_string(i % entry.cols) +
                    ", but " + quote_text(target_slot.name) + " has " +
                    std::to_string(target_rows) + " rows";
          return false;
        }
      }
    } else if (entry.dtype == DType::I64 &&
               !all_row_indices(static_cast<const int64_t*>(entry.data), index_count,
                                target_rows, index_none)) {
      const auto* data = static_cast<const int64_t*>(entry.data);
      for (size_t i = 0; i < index_count; ++i) {
        const int64_t value = data[i];
        if ((!index_none.has_value() || value != *index_none) &&
            (value < 0 || static_cast<uint64_t>(value) >= target_rows)) {
          failure = prefix + " has the index " + number_text(value) + " at row " +
                    std::to_string(i / entry.cols) + ", column " + std::to_string(i % entry.cols) +
                    ", but " + quote_text(target_slot.name) + " has " +
                    std::to_string(target_rows) + " rows";
          return false;
        }
      }
    }
  }

  const bool finite = param.finite &&
                      (param.kind == ParamKind::Array || param.kind == ParamKind::Scalar ||
                       is_mesh_vertices);
  const size_t value_count = entry.rows * entry.cols;
  if (finite && entry.dtype == DType::F64 &&
      !all_finite(static_cast<const double*>(entry.data), value_count)) {
    const auto* data = static_cast<const double*>(entry.data);
    for (size_t i = 0; i < value_count; ++i) {
      if (!std::isfinite(data[i])) {
        failure = prefix + " has the value " + number_text(data[i]) + " at row " +
                  std::to_string(i / entry.cols) + ", column " + std::to_string(i % entry.cols) +
                  (param.range_requested
                       ? ", but " + std::string(entry.name) + " must be " + range_text(param) +
                             " and must be finite"
                       : ", but the function accepts only finite values");
        return false;
      }
    }
  } else if (finite && entry.dtype == DType::F32 &&
             !all_finite(static_cast<const float*>(entry.data), value_count)) {
    const auto* data = static_cast<const float*>(entry.data);
    for (size_t i = 0; i < value_count; ++i) {
      if (!std::isfinite(data[i])) {
        failure = prefix + " has the value " + number_text(data[i]) + " at row " +
                  std::to_string(i / entry.cols) + ", column " + std::to_string(i % entry.cols) +
                  (param.range_requested
                       ? ", but " + std::string(entry.name) + " must be " + range_text(param) +
                             " and must be finite"
                       : ", but the function accepts only finite values");
        return false;
      }
    }
  }
  if (param.range_requested) {
    if (entry.dtype == DType::F64 &&
        !check_range(static_cast<const double*>(entry.data), value_count, param, prefix,
                     entry, failure)) {
      return false;
    }
    if (entry.dtype == DType::F32 &&
        !check_range(static_cast<const float*>(entry.data), value_count, param, prefix,
                     entry, failure)) {
      return false;
    }
    if (entry.dtype == DType::I32 &&
        !check_range(static_cast<const int32_t*>(entry.data), value_count, param, prefix,
                     entry, failure)) {
      return false;
    }
    if (entry.dtype == DType::I64 &&
        !check_range(static_cast<const int64_t*>(entry.data), value_count, param, prefix,
                     entry, failure)) {
      return false;
    }
    if (entry.dtype == DType::U8 &&
        !check_range(static_cast<const uint8_t*>(entry.data), value_count, param, prefix,
                     entry, failure)) {
      return false;
    }
  }
  return true;
}

bool check_ragged(const std::vector<ArraySlot>& slots,
                  size_t values_index,
                  size_t offsets_index,
                  const Reader::Entry& values,
                  const Reader::Entry& offsets,
                  bool input_side,
                  std::string& failure) {
  const std::string side = side_name(input_side);
  const std::string values_name = quote_text(slots[values_index].name);
  const std::string offsets_name = quote_text(slots[offsets_index].name);
  const auto* data = static_cast<const int32_t*>(offsets.data);
  const auto location = [&offsets](size_t index) {
    return " at row " + std::to_string(index / offsets.cols) + ", column " +
           std::to_string(index % offsets.cols);
  };
  if (offsets.rows == 0) {
    failure = side + " " + offsets_name + " must have one value or more";
    return false;
  }
  if (data[0] != 0) {
    failure = side + " " + offsets_name + " must start with 0, but it has the value " +
              std::to_string(data[0]) + location(0);
    return false;
  }
  for (size_t i = 1; i < offsets.rows; ++i) {
    if (data[i] < data[i - 1]) {
      failure = side + " " + offsets_name + " must not decrease, but it has the value " +
                std::to_string(data[i]) + location(i) + ", which is less than the previous value " +
                std::to_string(data[i - 1]) + location(i - 1);
      return false;
    }
  }
  if (data[offsets.rows - 1] < 0 || static_cast<uint64_t>(data[offsets.rows - 1]) != values.rows) {
    failure = side + " " + offsets_name + " must end with the value count of " + values_name +
              " (" + std::to_string(values.rows) + "), but it ends with the value " +
              std::to_string(data[offsets.rows - 1]) + location(offsets.rows - 1);
    return false;
  }
  return true;
}

template <class Entries>
bool bind_entries(const std::vector<ArraySlot>& slots,
                 const std::unordered_map<std::string, size_t>& names,
                 const Entries& entries,
                 std::string_view side,
                 std::vector<const Reader::Entry*>& bindings,
                 std::string& failure) {
  bindings.assign(slots.size(), nullptr);
  for (const Reader::Entry& entry : entries) {
    const auto found = names.find(std::string(entry.name));
    if (found == names.end()) {
      failure = std::string(side) + " " + quote_text(entry.name) + " is not an " +
                (side == "input" ? "input" : "output") + " of this function (its " +
                std::string(side == "input" ? "inputs are " : "outputs are ") +
                declared_names_text(slots) + ")";
      return false;
    }
    bindings[found->second] = &entry;
  }
  return true;
}

template <class Entries>
bool validate_side(const Signature& signature,
                   bool input_side,
                   const Entries& entries,
                   const std::vector<const Reader::Entry*>& input_bindings,
                   std::vector<const Reader::Entry*>& bindings,
                   std::string& failure) {
  const auto& slots = input_side ? signature.input_slots : signature.output_slots;
  const auto& names = input_side ? signature.input_by_name : signature.output_by_name;
  const auto& params = input_side ? signature.inputs : signature.outputs;
  const std::string side = side_name(input_side);
  if (!bind_entries(slots, names, entries, side, bindings, failure)) {
    return false;
  }
  const std::vector<const Reader::Entry*>& all_inputs = input_side ? bindings : input_bindings;

  for (size_t parameter = 0; parameter < params.size(); ++parameter) {
    const std::vector<size_t> indexes = parameter_slots(slots, parameter);
    size_t present = 0;
    size_t missing = 0;
    for (const size_t index : indexes) {
      if (bindings[index] != nullptr) {
        ++present;
      } else if (missing == 0) {
        missing = index + 1;
      }
    }
    if (present == 0 && params[parameter].is_optional) {
      continue;
    }
    if (present != indexes.size()) {
      if (present > 0) {
        const size_t missing_index = missing - 1;
        size_t present_index = indexes.front();
        for (const size_t index : indexes) {
          if (bindings[index] != nullptr) {
            present_index = index;
            break;
          }
        }
        failure = side + " " + quote_text(slots[missing_index].name) + " is missing, but " +
                  quote_text(slots[present_index].name) + " is present";
      } else {
        const size_t missing_index = indexes.front();
        failure = side + " " + quote_text(slots[missing_index].name) + " is missing (" +
                  names_text(entries, side) + ")";
      }
      return false;
    }

    for (const size_t index : indexes) {
      const Reader::Entry& entry = *bindings[index];
      if (!check_slot(signature, input_side, index, entry, all_inputs,
                      input_side ? std::vector<const Reader::Entry*>{} : bindings, failure)) {
        return false;
      }
    }
    if (params[parameter].kind == ParamKind::Ragged) {
      const size_t values_index = indexes[0];
      const size_t offsets_index = indexes[1];
      if (!check_ragged(slots, values_index, offsets_index, *bindings[values_index],
                        *bindings[offsets_index], input_side, failure)) {
        return false;
      }
    }
  }
  return true;
}

}

bool validate_input(const Signature& signature,
                    const Reader& input,
                    InputBindings& bindings,
                    std::string& failure) {
  const std::vector<const Reader::Entry*> none;
  return validate_side(signature, true, input.entries(), none, bindings.slots, failure);
}

bool validate_output(const Signature& signature,
                     const std::vector<Reader::Entry>& output,
                     const InputBindings& inputs,
                     std::string& failure) {
  std::vector<const Reader::Entry*> outputs;
  return validate_side(signature, false, output, inputs.slots, outputs, failure);
}

bool declares_input(const Signature& signature, std::string_view name) {
  return signature.input_by_name.find(std::string(name)) != signature.input_by_name.end();
}

std::string undeclared_input_message(const Signature& signature, std::string_view name) {
  return "input " + quote_text(name) + " is not an input of this function (its inputs are " +
         declared_names_text(signature.input_slots) + ")";
}

void attach_signature(Reader& reader, const Signature* signature) {
  reader.signature_ = signature;
  reader.signature_validated_ = true;
}

bool validated_mesh(const Reader& reader, std::string_view prefix) {
  if (!reader.signature_validated_ || reader.signature_ == nullptr) {
    return false;
  }
  for (const Param& param : reader.signature_->inputs) {
    const std::string_view name = param.name == nullptr ? std::string_view{} : param.name;
    if (param.kind == ParamKind::Mesh && name == prefix) {
      return true;
    }
  }
  return false;
}

bool validated_ragged(const Reader& reader, std::string_view name) {
  if (!reader.signature_validated_ || reader.signature_ == nullptr) {
    return false;
  }
  for (const Param& param : reader.signature_->inputs) {
    const std::string_view parameter_name = param.name == nullptr ? std::string_view{} : param.name;
    if (param.kind == ParamKind::Ragged && parameter_name == name) {
      return true;
    }
  }
  return false;
}

}
