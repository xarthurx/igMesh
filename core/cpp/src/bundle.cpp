// core/SPEC.md is the contract for this file.
#include "gsp/gsp.h"
#include "signature_internal.h"

#include <algorithm>
#include <bit>
#include <cmath>
#include <cstdlib>
#include <cstring>
#include <limits>
#include <map>
#include <new>
#include <numeric>
#include <utility>

// GspNative.cmake passes the content of core/VERSION.
#ifndef GSP_CORE_VERSION
  #define GSP_CORE_VERSION "unknown"
#endif

static_assert(std::endian::native == std::endian::little,
              "The bundle format is little-endian. The core reads and writes it directly.");
static_assert(sizeof(size_t) == 8, "The core needs a 64-bit platform.");

namespace gsp {
namespace {

constexpr uint64_t kHeaderSize = 16;
constexpr uint64_t kEntrySize = 40;
constexpr uint64_t kMaxNameLength = 255;
constexpr uint64_t kMaxU64 = std::numeric_limits<uint64_t>::max();
constexpr size_t kMaxWarnings = 16;
constexpr size_t kMaxWarningBytes = 1024;
constexpr std::string_view kWarningsName = "__warnings";
constexpr char kMagic[4] = {'G', 'S', 'P', 'B'};

// Returns the element size in bytes. Returns 0 if the dtype is not in the SPEC table.
uint64_t element_size(uint32_t dtype) {
  switch (static_cast<DType>(dtype)) {
    case DType::F64:
    case DType::I64:
      return 8;
    case DType::I32:
    case DType::F32:
      return 4;
    case DType::U8:
      return 1;
  }
  return 0;
}

const char* dtype_name(DType dtype) {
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

template <class T>
T load(const uint8_t* p) {
  T value;
  std::memcpy(&value, p, sizeof(T));
  return value;
}

template <class T>
void store(uint8_t* p, T value) {
  std::memcpy(p, &value, sizeof(T));
}

uint64_t align8(uint64_t n) {
  return (n + 7) & ~uint64_t{7};
}

std::string quote(std::string_view text) {
  return '"' + std::string(text) + '"';
}

std::string shape(uint64_t rows, uint64_t cols) {
  return std::to_string(rows) + " x " + std::to_string(cols);
}

size_t valid_utf8_character_length(std::string_view text, size_t position) {
  const auto byte = [text](size_t index) { return static_cast<unsigned char>(text[index]); };
  const unsigned char first = byte(position);
  if (first < 0x80) {
    return 1;
  }
  const auto continuation = [text, byte, position](size_t offset) {
    return offset < text.size() - position &&
           (byte(position + offset) & 0xC0) == 0x80;
  };
  if (first >= 0xC2 && first <= 0xDF) {
    return continuation(1) ? 2 : 0;
  }
  if (first >= 0xE0 && first <= 0xEF && continuation(1) && continuation(2)) {
    const bool overlong = first == 0xE0 && byte(position + 1) < 0xA0;
    const bool surrogate = first == 0xED && byte(position + 1) > 0x9F;
    return !overlong && !surrogate ? 3 : 0;
  }
  if (first >= 0xF0 && first <= 0xF4 && continuation(1) && continuation(2) &&
      continuation(3)) {
    const bool overlong = first == 0xF0 && byte(position + 1) < 0x90;
    const bool too_large = first == 0xF4 && byte(position + 1) > 0x8F;
    return !overlong && !too_large ? 4 : 0;
  }
  return 0;
}

size_t invalid_utf8_subsequence_length(std::string_view text, size_t position) {
  const auto byte = [text](size_t index) { return static_cast<unsigned char>(text[index]); };
  const unsigned char first = byte(position);
  size_t length = 0;
  if (first >= 0xC2 && first <= 0xDF) {
    length = 2;
  } else if (first >= 0xE0 && first <= 0xEF) {
    length = 3;
  } else if (first >= 0xF0 && first <= 0xF4) {
    length = 4;
  } else {
    return 1;
  }

  size_t consumed = 1;
  for (size_t offset = 1; offset < length && offset < text.size() - position; ++offset) {
    const unsigned char next = byte(position + offset);
    if ((next & 0xC0) != 0x80) {
      break;
    }
    if (offset == 1 && ((first == 0xE0 && next < 0xA0) ||
                        (first == 0xED && next > 0x9F) ||
                        (first == 0xF0 && next < 0x90) ||
                        (first == 0xF4 && next > 0x8F))) {
      break;
    }
    ++consumed;
  }
  return consumed;
}

std::string normalize_warning(std::string_view message) {
  constexpr std::string_view replacement = "\xEF\xBF\xBD";
  std::string normalized;
  normalized.reserve(std::min(message.size(), kMaxWarningBytes + 1));

  bool too_long = false;
  for (size_t position = 0; position < message.size();) {
    const unsigned char byte = static_cast<unsigned char>(message[position]);
    std::string_view part;
    size_t consumed = 1;
    char space = ' ';
    if (byte == 0 || byte == '\r' || byte == '\n') {
      part = std::string_view(&space, 1);
    } else if (byte < 0x80) {
      part = message.substr(position, 1);
    } else {
      const size_t character_length = valid_utf8_character_length(message, position);
      if (character_length == 0) {
        part = replacement;
        consumed = invalid_utf8_subsequence_length(message, position);
      } else {
        part = message.substr(position, character_length);
        consumed = character_length;
      }
    }

    if (part.size() > kMaxWarningBytes - normalized.size()) {
      too_long = true;
      break;
    }
    normalized.append(part.data(), part.size());
    position += consumed;
  }

  if (too_long) {
    size_t prefix_length = std::min(normalized.size(), kMaxWarningBytes - 3);
    while (prefix_length > 0 && prefix_length < normalized.size() &&
           (static_cast<unsigned char>(normalized[prefix_length]) & 0xC0) == 0x80) {
      --prefix_length;
    }
    normalized.resize(prefix_length);
    normalized += "...";
  }
  return normalized;
}

// Computes rows * cols * element size. Returns false if the result overflows 64 bits.
bool data_size(uint64_t rows, uint64_t cols, uint64_t element, uint64_t& bytes) {
  if (cols != 0 && rows > kMaxU64 / cols) {
    return false;
  }
  const uint64_t count = rows * cols;
  if (count > kMaxU64 / element) {
    return false;
  }
  bytes = count * element;
  return true;
}

// Throws BadInput for entry `index`. `name` is empty if the name is not known.
[[noreturn]] void bad_entry(uint64_t index, std::string_view name, const std::string& problem) {
  const std::string label = name.empty() ? "" : " (" + quote(name) + ")";
  throw BadInput("the input bundle is malformed: entry " + std::to_string(index) + label + " " +
                 problem);
}

// Lists the names of a bundle for an error message.
std::string list_names(const std::vector<Reader::Entry>& entries) {
  if (entries.empty()) {
    return "the input has no arrays";
  }
  const size_t shown = std::min<size_t>(entries.size(), 20);
  std::string text = "the input has ";
  for (size_t i = 0; i < shown; ++i) {
    text += (i == 0 ? "" : ", ") + quote(entries[i].name);
  }
  if (shown < entries.size()) {
    text += " and " + std::to_string(entries.size() - shown) + " more";
  }
  return text;
}

}  // namespace

Reader::Reader(const uint8_t* data, uint64_t len) {
  // A length of 0 means that there is no input bundle. The reader then has no entries.
  // It does not read the pointer, which can be NULL.
  if (len == 0) {
    return;
  }
  if (data == nullptr) {
    throw BadInput("the input pointer is NULL, but the input length is " + std::to_string(len));
  }
  if (len < kHeaderSize) {
    throw BadInput("the input bundle has " + std::to_string(len) +
                   " bytes, but a bundle has 16 bytes or more");
  }
  if (reinterpret_cast<uintptr_t>(data) % 8 != 0) {
    // The array views need 8-byte alignment. Copy the bundle to aligned storage.
    owned_.resize(len / 8 + 1);
    std::memcpy(owned_.data(), data, len);
    data = reinterpret_cast<const uint8_t*>(owned_.data());
  }
  if (std::memcmp(data, kMagic, sizeof(kMagic)) != 0) {
    throw BadInput("the input bundle does not start with the magic bytes \"GSPB\"");
  }
  const uint32_t version = load<uint32_t>(data + 4);
  if (version != kBundleFormat) {
    throw BadInput("the input bundle has the format version " + std::to_string(version) +
                   ", but this library reads version " + std::to_string(kBundleFormat));
  }
  const uint64_t count = load<uint32_t>(data + 8);
  const uint64_t table_end = kHeaderSize + kEntrySize * count;
  if (table_end > len) {
    throw BadInput("the input bundle has " + std::to_string(len) + " bytes, but its " +
                   std::to_string(count) + " entries need " + std::to_string(table_end));
  }

  entries_.reserve(count);
  for (uint64_t i = 0; i < count; ++i) {
    const uint8_t* entry = data + kHeaderSize + kEntrySize * i;
    const uint64_t name_off = load<uint32_t>(entry);
    const uint64_t name_len = load<uint32_t>(entry + 4);
    const uint32_t dtype = load<uint32_t>(entry + 8);
    const uint64_t rows = load<uint64_t>(entry + 16);
    const uint64_t cols = load<uint64_t>(entry + 24);
    const uint64_t data_off = load<uint64_t>(entry + 32);
    const uint64_t element = element_size(dtype);
    uint64_t bytes = 0;

    if (name_len == 0) {
      bad_entry(i, {}, "has an empty name");
    }
    if (name_len > kMaxNameLength) {
      bad_entry(i, {}, "has a name of " + std::to_string(name_len) + " bytes; the maximum is 255");
    }
    if (name_off > len || name_len > len - name_off) {
      bad_entry(i, {}, "has a name outside the bundle");
    }
    const std::string_view name(reinterpret_cast<const char*>(data) + name_off, name_len);
    if (element == 0) {
      bad_entry(i, name, "has the unknown dtype " + std::to_string(dtype));
    }
    if (!data_size(rows, cols, element, bytes)) {
      bad_entry(i, name, "has the shape " + shape(rows, cols) + ", which is too large");
    }
    if (data_off % 8 != 0) {
      bad_entry(i, name,
                "has the data offset " + std::to_string(data_off) +
                    ", which is not a multiple of 8");
    }
    if (data_off > len || bytes > len - data_off) {
      bad_entry(i, name, "has data outside the bundle");
    }
    entries_.push_back(Entry{name, static_cast<DType>(dtype), rows, cols, data + data_off});
  }

  // Sort the entry indices by name. Two equal names are then adjacent.
  by_name_.resize(entries_.size());
  std::iota(by_name_.begin(), by_name_.end(), uint32_t{0});
  std::sort(by_name_.begin(), by_name_.end(),
            [this](uint32_t a, uint32_t b) { return entries_[a].name < entries_[b].name; });
  for (size_t i = 1; i < by_name_.size(); ++i) {
    const std::string_view name = entries_[by_name_[i]].name;
    if (name == entries_[by_name_[i - 1]].name) {
      throw BadInput("the input bundle is malformed: two entries have the name " + quote(name));
    }
  }
}

const Reader::Entry* Reader::find(std::string_view name) const {
  const auto it = std::lower_bound(
      by_name_.begin(), by_name_.end(), name,
      [this](uint32_t index, std::string_view key) { return entries_[index].name < key; });
  if (it == by_name_.end() || entries_[*it].name != name) {
    return nullptr;
  }
  return &entries_[*it];
}

bool Reader::has(std::string_view name) const {
  if (signature_ != nullptr && !detail::declares_input(*signature_, name)) {
    throw BadInput(detail::undeclared_input_message(*signature_, name));
  }
  return find(name) != nullptr;
}

std::vector<std::string> Reader::names() const {
  std::vector<std::string> result;
  result.reserve(entries_.size());
  for (const Entry& entry : entries_) {
    result.emplace_back(entry.name);
  }
  return result;
}

const Reader::Entry& Reader::require(std::string_view name, DType dtype, size_t cols) const {
  if (signature_ != nullptr && !detail::declares_input(*signature_, name)) {
    throw BadInput(detail::undeclared_input_message(*signature_, name));
  }
  const Entry* entry = find(name);
  if (entry == nullptr) {
    throw BadInput("input " + quote(name) + " is missing (" + list_names(entries_) + ")");
  }
  if (entry->dtype != dtype) {
    throw BadInput("input " + quote(name) + " must have the type " + dtype_name(dtype) +
                   ", but it has the type " + dtype_name(entry->dtype));
  }
  if (cols != 0 && entry->cols != cols) {
    throw BadInput("input " + quote(name) + " must have " + std::to_string(cols) +
                   (cols == 1 ? " column" : " columns") + ", but its shape is " +
                   shape(entry->rows, entry->cols));
  }
  return *entry;
}

const void* Reader::scalar_data(std::string_view name, DType dtype) const {
  const Entry& entry = require(name, dtype, 0);
  if (entry.rows != 1 || entry.cols != 1) {
    throw BadInput("input " + quote(name) + " must be a scalar (a 1 x 1 array), but its shape is " +
                   shape(entry.rows, entry.cols));
  }
  return entry.data;
}

std::string Reader::str(std::string_view name) const {
  const Entry& entry = require(name, DType::U8, 0);
  if (entry.cols != 1) {
    throw BadInput("input " + quote(name) + " must be a string (an n x 1 array), but its shape is " +
                   shape(entry.rows, entry.cols));
  }
  return std::string(static_cast<const char*>(entry.data), entry.rows);
}

std::vector<std::vector<int32_t>> Reader::ragged_i32(std::string_view name) const {
  const std::string values_name = std::string(name) + ".values";
  const std::string offsets_name = std::string(name) + ".offsets";
  const ArrayView<int32_t> values = i32(values_name, 1);
  const ArrayView<int32_t> offsets = i32(offsets_name, 1);
  const size_t count = offsets.rows;
  if (!detail::validated_ragged(*this, name)) {
    const std::string label = "input " + quote(offsets_name);
    const auto location = [&offsets](size_t index) {
      return " at row " + std::to_string(index / offsets.cols) + ", column " +
             std::to_string(index % offsets.cols);
    };
    if (count == 0) {
      throw BadInput(label + " must have one value or more");
    }
    if (offsets[0] != 0) {
      throw BadInput(label + " must start with 0, but it has the value " +
                     std::to_string(offsets[0]) + location(0));
    }
    for (size_t i = 1; i < count; ++i) {
      if (offsets[i] < offsets[i - 1]) {
        throw BadInput(label + " must not decrease, but it has the value " +
                       std::to_string(offsets[i]) + location(i) +
                       ", which is less than the previous value " +
                       std::to_string(offsets[i - 1]) + location(i - 1));
      }
    }
    if (static_cast<uint64_t>(offsets[count - 1]) != values.size()) {
      throw BadInput(label + " must end with the value count of " + quote(values_name) + " (" +
                     std::to_string(values.size()) + "), but it ends with the value " +
                     std::to_string(offsets[count - 1]) + location(count - 1));
    }
  }
  std::vector<std::vector<int32_t>> lists(count - 1);
  for (size_t i = 0; i + 1 < count; ++i) {
    lists[i].assign(values.data + offsets[i], values.data + offsets[i + 1]);
  }
  return lists;
}

void* Writer::alloc_raw(std::string_view name, DType dtype, size_t rows, size_t cols) {
  return alloc_raw_impl(name, dtype, rows, cols, false);
}

void* Writer::alloc_raw_impl(std::string_view name,
                             DType dtype,
                             size_t rows,
                             size_t cols,
                             bool allow_reserved) {
  const uint64_t element = element_size(static_cast<uint32_t>(dtype));
  uint64_t bytes = 0;
  if (name.empty() || name.size() > kMaxNameLength) {
    throw WriterError("output " + quote(name) + " has a name of " + std::to_string(name.size()) +
                      " bytes, but a name has 1 to 255 bytes");
  }
  if (!allow_reserved && name.starts_with("__")) {
    throw WriterError("output " + quote(name) + " uses a reserved name that starts with __");
  }
  if (element == 0) {
    throw WriterError("output " + quote(name) + " has an unknown dtype");
  }
  if (!data_size(rows, cols, element, bytes)) {
    throw WriterError("output " + quote(name) + " has the shape " + shape(rows, cols) +
                      ", which is too large");
  }
  if (names_.find(name) != names_.end()) {
    throw WriterError("output " + quote(name) +
                      " was added two times. This is a programming error in the function.");
  }
  // Whole 8-byte words give the alignment and the zero padding that the format needs.
  auto storage = std::make_unique<uint64_t[]>(bytes / 8 + (bytes % 8 != 0 ? 1 : 0));
  names_.emplace(name);
  entries_.push_back(Entry{std::string(name), dtype, rows, cols, bytes, std::move(storage)});
  return entries_.back().data.get();
}

void Writer::add_raw(std::string_view name,
                     DType dtype,
                     const void* data,
                     size_t rows,
                     size_t cols) {
  if (data == nullptr && rows != 0 && cols != 0) {
    throw WriterError("output " + quote(name) + " has a NULL data pointer, but its shape is " +
                      shape(rows, cols));
  }
  void* storage = alloc_raw(name, dtype, rows, cols);
  const uint64_t bytes = entries_.back().bytes;
  if (bytes > 0) {
    std::memcpy(storage, data, bytes);
  }
}

void Writer::add_raw_core(std::string_view name,
                          DType dtype,
                          const void* data,
                          size_t rows,
                          size_t cols) {
  if (data == nullptr && rows != 0 && cols != 0) {
    throw WriterError("output " + quote(name) + " has a NULL data pointer, but its shape is " +
                      shape(rows, cols));
  }
  void* storage = alloc_raw_impl(name, dtype, rows, cols, true);
  const uint64_t bytes = entries_.back().bytes;
  if (bytes > 0) {
    std::memcpy(storage, data, bytes);
  }
}

void Writer::add_str(std::string_view name, std::string_view utf8) {
  add_raw(name, DType::U8, utf8.data(), utf8.size(), 1);
}

void Writer::add_ragged_i32(std::string_view name,
                            const std::vector<std::vector<int32_t>>& lists) {
  uint64_t total = 0;
  for (const std::vector<int32_t>& list : lists) {
    total += list.size();
  }
  // An offset is a 32-bit value.
  if (total > static_cast<uint64_t>(std::numeric_limits<int32_t>::max())) {
    throw WriterError("output " + quote(name) + " has " + std::to_string(total) +
                      " values, but a list of integer lists has 2147483647 values or fewer");
  }
  int32_t* values = alloc_i32(std::string(name) + ".values", total, 1);
  int32_t* offsets = alloc_i32(std::string(name) + ".offsets", lists.size() + 1, 1);
  int32_t position = 0;
  for (const std::vector<int32_t>& list : lists) {
    *offsets++ = position;
    if (!list.empty()) {
      std::memcpy(values + position, list.data(), list.size() * sizeof(int32_t));
    }
    position += static_cast<int32_t>(list.size());
  }
  *offsets = position;
}

void Writer::warn(std::string_view message) {
  std::string normalized = normalize_warning(message);
  if (normalized.empty()) {
    return;
  }
  if (warnings_.size() < kMaxWarnings) {
    warnings_.emplace_back(std::move(normalized));
  } else {
    ++dropped_warning_count_;
  }
}

namespace detail {

void WriterAccess::append_warnings(Writer& writer) {
  if (writer.warnings_.empty()) {
    return;
  }
  std::string text;
  const size_t retained_count = writer.dropped_warning_count_ == 0
                                    ? writer.warnings_.size()
                                    : kMaxWarnings - 1;
  for (size_t i = 0; i < retained_count; ++i) {
    if (!text.empty()) {
      text.push_back('\n');
    }
    text += writer.warnings_[i];
  }
  if (writer.dropped_warning_count_ != 0) {
    if (!text.empty()) {
      text.push_back('\n');
    }
    text += std::to_string(writer.dropped_warning_count_ + 1);
    text += " more warnings are not shown.";
  }
  writer.add_raw_core(kWarningsName, DType::U8,
                      reinterpret_cast<const uint8_t*>(text.data()), text.size(), 1);
}

void WriterAccess::echo_entry(Writer& writer, const Reader::Entry& entry) {
  writer.add_raw_core(entry.name, entry.dtype, entry.data, entry.rows, entry.cols);
}

}  // namespace detail

uint64_t Writer::byte_size() const {
  uint64_t size = kHeaderSize + kEntrySize * entries_.size();
  for (const Entry& entry : entries_) {
    size += entry.name.size();
  }
  // A name offset is a 32-bit value.
  if (size > std::numeric_limits<uint32_t>::max()) {
    throw WriterError("the output bundle has too many entries: " + std::to_string(entries_.size()));
  }
  size = align8(size);
  for (const Entry& entry : entries_) {
    size += align8(entry.bytes);
  }
  return size;
}

void Writer::write_to(uint8_t* dst) const noexcept {
  const uint64_t table_end = kHeaderSize + kEntrySize * entries_.size();
  uint64_t names_end = table_end;
  for (const Entry& entry : entries_) {
    names_end += entry.name.size();
  }

  std::memcpy(dst, kMagic, sizeof(kMagic));
  store<uint32_t>(dst + 4, kBundleFormat);
  store<uint32_t>(dst + 8, static_cast<uint32_t>(entries_.size()));
  store<uint32_t>(dst + 12, 0);

  uint8_t* slot = dst + kHeaderSize;
  uint64_t name_off = table_end;
  uint64_t data_off = align8(names_end);
  std::memset(dst + names_end, 0, data_off - names_end);
  for (const Entry& entry : entries_) {
    store<uint32_t>(slot, static_cast<uint32_t>(name_off));
    store<uint32_t>(slot + 4, static_cast<uint32_t>(entry.name.size()));
    store<uint32_t>(slot + 8, static_cast<uint32_t>(entry.dtype));
    store<uint32_t>(slot + 12, 0);
    store<uint64_t>(slot + 16, entry.rows);
    store<uint64_t>(slot + 24, entry.cols);
    store<uint64_t>(slot + 32, data_off);
    std::memcpy(dst + name_off, entry.name.data(), entry.name.size());
    if (entry.bytes > 0) {
      std::memcpy(dst + data_off, entry.data.get(), entry.bytes);
    }
    // Fill the gap after the data block with zeros.
    const uint64_t block = align8(entry.bytes);
    std::memset(dst + data_off + entry.bytes, 0, block - entry.bytes);
    slot += kEntrySize;
    name_off += entry.name.size();
    data_off += block;
  }
}

std::vector<uint8_t> Writer::to_bytes() const {
  std::vector<uint8_t> bytes(byte_size());
  write_to(bytes.data());
  return bytes;
}

std::vector<Reader::Entry> Writer::descriptors() const {
  std::vector<Reader::Entry> result;
  result.reserve(entries_.size());
  for (const Entry& entry : entries_) {
    result.push_back({entry.name, entry.dtype, static_cast<size_t>(entry.rows),
                      static_cast<size_t>(entry.cols), entry.data.get()});
  }
  return result;
}

MeshView read_mesh(const Reader& in, std::string_view prefix) {
  const std::string vertex_name = prefix.empty() ? "V" : std::string(prefix) + ".V";
  const std::string face_name = prefix.empty() ? "F" : std::string(prefix) + ".F";
  MeshView mesh{in.f64(vertex_name, 3), in.i32(face_name)};
  if (mesh.F.cols != 3 && mesh.F.cols != 4) {
    throw BadInput("input " + quote(face_name) + " must have 3 or 4 columns, but its shape is " +
                   std::to_string(mesh.F.rows) + " x " + std::to_string(mesh.F.cols));
  }
  if (!detail::validated_mesh(in, prefix)) {
    for (size_t i = 0; i < mesh.F.size(); ++i) {
      const int32_t index = mesh.F[i];
      if (index < 0 || static_cast<uint64_t>(index) >= mesh.V.rows) {
        throw BadInput("input " + quote(face_name) + " has the index " + std::to_string(index) +
                       " at row " + std::to_string(i / mesh.F.cols) + ", column " +
                       std::to_string(i % mesh.F.cols) + ", but " + quote(vertex_name) +
                       " has " + std::to_string(mesh.V.rows) + " rows");
      }
    }
  }
  return mesh;
}

void add_mesh(Writer& out, const MeshView& mesh, std::string_view prefix) {
  add_mesh(out, mesh.V, mesh.F, prefix);
}

void add_mesh(Writer& out,
              const double* V,
              size_t vertex_count,
              const int32_t* F,
              size_t face_count,
              size_t face_size,
              std::string_view prefix) {
  if (face_size != 3 && face_size != 4) {
    throw WriterError("mesh face size must be 3 or 4, but it is " + std::to_string(face_size));
  }
  add_mesh(out,
           ArrayView<double>{V, vertex_count, 3},
           ArrayView<int32_t>{F, face_count, face_size},
           prefix);
}

void add_mesh(Writer& out,
              const ArrayView<double>& vertices,
              const ArrayView<int32_t>& faces,
              std::string_view prefix) {
  const std::string vertex_name = prefix.empty() ? "V" : std::string(prefix) + ".V";
  const std::string face_name = prefix.empty() ? "F" : std::string(prefix) + ".F";
  out.add_f64(vertex_name, vertices.data, vertices.rows, vertices.cols);
  out.add_i32(face_name, faces.data, faces.rows, faces.cols);
}

}  // namespace gsp
