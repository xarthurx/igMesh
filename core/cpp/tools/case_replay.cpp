#include <algorithm>
#include <array>
#include <bit>
#include <cerrno>
#include <climits>
#include <chrono>
#include <cstdint>
#include <cstring>
#include <dlfcn.h>
#include <filesystem>
#include <fstream>
#include <iostream>
#include <iterator>
#include <limits>
#include <new>
#include <optional>
#include <set>
#include <span>
#include <stdexcept>
#include <string>
#include <string_view>
#include <utility>
#include <vector>

#include <poll.h>
#include <signal.h>
#include <sys/types.h>
#include <sys/wait.h>
#include <unistd.h>

namespace {

namespace fs = std::filesystem;

constexpr std::uint32_t kBundleVersion = 1;
constexpr std::size_t kHeaderSize = 16;
constexpr std::size_t kEntrySize = 40;
constexpr std::int32_t kAbiVersion = 2;

enum class DType : std::uint32_t {
  f64 = 1,
  i32 = 2,
  u8 = 3,
  i64 = 4,
  f32 = 5,
};

struct Entry {
  std::string name;
  DType type{};
  std::uint64_t rows{};
  std::uint64_t cols{};
  std::vector<std::uint8_t> data;
};

struct CaseFile {
  fs::path path;
  std::string function;
  std::vector<Entry> input;
  std::optional<std::string> error;
};

struct Call {
  std::string function;
  fs::path case_path;
  std::string change;
  std::vector<std::uint8_t> input;
  std::optional<std::string> expected_error;
  bool parse_success_bundle{};
};

struct CallResult {
  std::int32_t status{-1};
  std::uint8_t output_read{};
  std::uint8_t bundle_valid{};
  std::uint8_t error_contains{};
  std::uint64_t checksum{};
};

using AbiVersion = std::int32_t (*)();
using GspCall = std::int32_t (*)(const char*, const std::uint8_t*, std::uint64_t,
                                 std::uint8_t**, std::uint64_t*);
using GspFree = void (*)(std::uint8_t*);

struct NativeApi {
  void* handle{};
  AbiVersion abi_version{};
  GspCall call{};
  GspFree free{};

  ~NativeApi() {
    if (handle != nullptr) {
      dlclose(handle);
    }
  }
};

std::uint32_t read_u32(std::span<const std::uint8_t> bytes, std::size_t offset) {
  return static_cast<std::uint32_t>(bytes[offset]) |
         (static_cast<std::uint32_t>(bytes[offset + 1]) << 8U) |
         (static_cast<std::uint32_t>(bytes[offset + 2]) << 16U) |
         (static_cast<std::uint32_t>(bytes[offset + 3]) << 24U);
}

std::uint64_t read_u64(std::span<const std::uint8_t> bytes, std::size_t offset) {
  std::uint64_t value = 0;
  for (std::size_t i = 0; i < 8; ++i) {
    value |= static_cast<std::uint64_t>(bytes[offset + i]) << (i * 8U);
  }
  return value;
}

void write_u32(std::vector<std::uint8_t>& bytes, std::size_t offset,
               std::uint32_t value) {
  for (std::size_t i = 0; i < 4; ++i) {
    bytes[offset + i] = static_cast<std::uint8_t>(value >> (i * 8U));
  }
}

void write_u64(std::vector<std::uint8_t>& bytes, std::size_t offset,
               std::uint64_t value) {
  for (std::size_t i = 0; i < 8; ++i) {
    bytes[offset + i] = static_cast<std::uint8_t>(value >> (i * 8U));
  }
}

std::size_t element_size(DType type) {
  switch (type) {
    case DType::f64:
    case DType::i64:
      return 8;
    case DType::i32:
    case DType::f32:
      return 4;
    case DType::u8:
      return 1;
  }
  throw std::runtime_error("the bundle has an unknown data type");
}

std::string_view dtype_name(DType type) {
  switch (type) {
    case DType::f64:
      return "f64";
    case DType::i32:
      return "i32";
    case DType::u8:
      return "u8";
    case DType::i64:
      return "i64";
    case DType::f32:
      return "f32";
  }
  throw std::runtime_error("the bundle has an unknown data type");
}

std::size_t checked_data_size(std::uint64_t rows, std::uint64_t cols,
                              std::size_t item_size) {
  if (cols != 0 && rows > std::numeric_limits<std::uint64_t>::max() / cols) {
    throw std::runtime_error("the bundle array shape overflows");
  }
  const std::uint64_t count = rows * cols;
  if (item_size != 0 && count > std::numeric_limits<std::uint64_t>::max() / item_size) {
    throw std::runtime_error("the bundle array size overflows");
  }
  const std::uint64_t size = count * item_size;
  if (size > std::numeric_limits<std::size_t>::max()) {
    throw std::runtime_error("the bundle array is too large for this process");
  }
  return static_cast<std::size_t>(size);
}

std::vector<Entry> parse_bundle(std::span<const std::uint8_t> bytes) {
  if (bytes.size() < kHeaderSize) {
    throw std::runtime_error("the bundle is shorter than its header");
  }
  if (bytes[0] != 'G' || bytes[1] != 'S' || bytes[2] != 'P' || bytes[3] != 'B') {
    throw std::runtime_error("the bundle magic is not GSPB");
  }
  if (read_u32(bytes, 4) != kBundleVersion) {
    throw std::runtime_error("the bundle format version is not 1");
  }
  const std::uint32_t count = read_u32(bytes, 8);
  if (read_u32(bytes, 12) != 0) {
    throw std::runtime_error("the bundle header reserved value is not zero");
  }
  if (count > (bytes.size() - kHeaderSize) / kEntrySize) {
    throw std::runtime_error("the bundle entry table is outside the bundle");
  }

  std::vector<Entry> entries;
  entries.reserve(count);
  std::set<std::string, std::less<>> names;
  for (std::uint32_t index = 0; index < count; ++index) {
    const std::size_t table = kHeaderSize + static_cast<std::size_t>(index) * kEntrySize;
    const std::uint32_t name_offset = read_u32(bytes, table);
    const std::uint32_t name_length = read_u32(bytes, table + 4);
    const std::uint32_t raw_type = read_u32(bytes, table + 8);
    if (read_u32(bytes, table + 12) != 0) {
      throw std::runtime_error("the bundle entry reserved value is not zero");
    }
    const std::uint64_t rows = read_u64(bytes, table + 16);
    const std::uint64_t cols = read_u64(bytes, table + 24);
    const std::uint64_t data_offset = read_u64(bytes, table + 32);
    if (name_length == 0 || name_length > 255 || name_offset > bytes.size() ||
        name_length > bytes.size() - name_offset) {
      throw std::runtime_error("a bundle entry name is outside the bundle");
    }
    const DType type = static_cast<DType>(raw_type);
    const std::size_t size = checked_data_size(rows, cols, element_size(type));
    if (data_offset % 8 != 0 || data_offset > bytes.size() ||
        size > bytes.size() - static_cast<std::size_t>(data_offset)) {
      throw std::runtime_error("a bundle data block is outside the bundle");
    }
    std::string name(reinterpret_cast<const char*>(bytes.data() + name_offset), name_length);
    if (!names.insert(name).second) {
      throw std::runtime_error("the bundle has a duplicate entry name");
    }
    Entry entry{name, type, rows, cols, {}};
    const std::size_t start = static_cast<std::size_t>(data_offset);
    entry.data.assign(bytes.begin() + static_cast<std::ptrdiff_t>(start),
                      bytes.begin() + static_cast<std::ptrdiff_t>(start + size));
    entries.push_back(std::move(entry));
  }
  return entries;
}

std::vector<std::uint8_t> write_bundle(const std::vector<Entry>& entries) {
  if (entries.size() > std::numeric_limits<std::uint32_t>::max()) {
    throw std::runtime_error("the bundle has too many entries");
  }
  std::size_t size = kHeaderSize + entries.size() * kEntrySize;
  std::vector<std::uint32_t> name_offsets;
  name_offsets.reserve(entries.size());
  for (const Entry& entry : entries) {
    if (entry.name.empty() || entry.name.size() > 255 ||
        size > std::numeric_limits<std::uint32_t>::max()) {
      throw std::runtime_error("a bundle entry name is invalid");
    }
    name_offsets.push_back(static_cast<std::uint32_t>(size));
    size += entry.name.size();
  }
  size = (size + 7U) & ~std::size_t{7U};
  std::vector<std::uint64_t> data_offsets;
  data_offsets.reserve(entries.size());
  for (const Entry& entry : entries) {
    const std::size_t expected = checked_data_size(entry.rows, entry.cols,
                                                   element_size(entry.type));
    if (entry.data.size() != expected) {
      throw std::runtime_error("a bundle entry has a wrong data size");
    }
    data_offsets.push_back(size);
    size += expected;
    size = (size + 7U) & ~std::size_t{7U};
  }

  std::vector<std::uint8_t> bytes(size, 0);
  bytes[0] = 'G';
  bytes[1] = 'S';
  bytes[2] = 'P';
  bytes[3] = 'B';
  write_u32(bytes, 4, kBundleVersion);
  write_u32(bytes, 8, static_cast<std::uint32_t>(entries.size()));
  for (std::size_t i = 0; i < entries.size(); ++i) {
    const Entry& entry = entries[i];
    const std::size_t table = kHeaderSize + i * kEntrySize;
    write_u32(bytes, table, name_offsets[i]);
    write_u32(bytes, table + 4, static_cast<std::uint32_t>(entry.name.size()));
    write_u32(bytes, table + 8, static_cast<std::uint32_t>(entry.type));
    write_u64(bytes, table + 16, entry.rows);
    write_u64(bytes, table + 24, entry.cols);
    write_u64(bytes, table + 32, data_offsets[i]);
    std::copy(entry.name.begin(), entry.name.end(),
              bytes.begin() + static_cast<std::ptrdiff_t>(name_offsets[i]));
    std::copy(entry.data.begin(), entry.data.end(),
              bytes.begin() + static_cast<std::ptrdiff_t>(data_offsets[i]));
  }
  return bytes;
}

std::string read_string(const Entry& entry) {
  if (entry.type != DType::u8 || entry.cols != 1) {
    throw std::runtime_error("case string entry " + entry.name + " is not a u8 column");
  }
  return std::string(entry.data.begin(), entry.data.end());
}

bool valid_function_name(std::string_view name) {
  bool part_has_char = false;
  std::size_t dots = 0;
  for (char value : name) {
    if (value == '.') {
      if (!part_has_char) {
        return false;
      }
      ++dots;
      part_has_char = false;
    } else if ((value >= 'a' && value <= 'z') || (value >= '0' && value <= '9') ||
               value == '_') {
      part_has_char = true;
    } else {
      return false;
    }
  }
  return dots > 0 && part_has_char;
}

CaseFile read_case(const fs::path& path, const fs::path& cases_dir) {
  std::ifstream stream(path, std::ios::binary);
  if (!stream) {
    throw std::runtime_error("cannot open case file");
  }
  std::vector<std::uint8_t> bytes((std::istreambuf_iterator<char>(stream)),
                                  std::istreambuf_iterator<char>());
  if (stream.bad()) {
    throw std::runtime_error("cannot read case file");
  }
  const std::vector<Entry> entries = parse_bundle(bytes);
  CaseFile result;
  result.path = path.lexically_relative(cases_dir);
  bool has_function = false;
  for (const Entry& entry : entries) {
    if (entry.name == "__fn") {
      result.function = read_string(entry);
      has_function = true;
      if (!valid_function_name(result.function)) {
        throw std::runtime_error("case entry __fn is not a function name");
      }
    } else if (entry.name == "__error") {
      result.error = read_string(entry);
      if (result.error->empty()) {
        throw std::runtime_error("case entry __error is empty");
      }
    } else if (entry.name.starts_with("in/")) {
      if (entry.name.size() == 3) {
        throw std::runtime_error("case input has no array name");
      }
      Entry input = entry;
      input.name.erase(0, 3);
      result.input.push_back(std::move(input));
    } else if (entry.name.starts_with("out/") || entry.name == "__rtol" ||
               entry.name == "__atol" || entry.name == "__loose" ||
               entry.name == "__unstable" || entry.name == "__warnings") {
      continue;
    } else {
      throw std::runtime_error("case file has an unknown entry " + entry.name);
    }
  }
  if (!has_function) {
    throw std::runtime_error("case entry __fn is missing");
  }
  return result;
}

void append_i32(std::vector<std::uint8_t>& data, std::size_t index,
                std::int32_t value) {
  const std::uint32_t bits = static_cast<std::uint32_t>(value);
  for (std::size_t byte = 0; byte < 4; ++byte) {
    data[index * 4 + byte] = static_cast<std::uint8_t>(bits >> (byte * 8U));
  }
}

std::uint32_t read_i32_bits(const std::vector<std::uint8_t>& data, std::size_t index) {
  const std::size_t offset = index * 4;
  return static_cast<std::uint32_t>(data[offset]) |
         (static_cast<std::uint32_t>(data[offset + 1]) << 8U) |
         (static_cast<std::uint32_t>(data[offset + 2]) << 16U) |
         (static_cast<std::uint32_t>(data[offset + 3]) << 24U);
}

void append_f64(std::vector<std::uint8_t>& data, std::size_t index,
                std::uint64_t bits) {
  for (std::size_t byte = 0; byte < 8; ++byte) {
    data[index * 8 + byte] = static_cast<std::uint8_t>(bits >> (byte * 8U));
  }
}

void append_f32(std::vector<std::uint8_t>& data, std::size_t index,
                std::uint32_t bits) {
  for (std::size_t byte = 0; byte < 4; ++byte) {
    data[index * 4 + byte] = static_cast<std::uint8_t>(bits >> (byte * 8U));
  }
}

std::string quote_name(std::string_view name) {
  return "\"" + std::string(name) + "\"";
}

void add_entry_call(std::vector<Call>& calls, const CaseFile& test_case,
                    std::size_t entry_index, std::string description,
                    std::optional<Entry> replacement) {
  std::vector<Entry> changed;
  changed.reserve(test_case.input.size());
  for (std::size_t i = 0; i < test_case.input.size(); ++i) {
    if (i != entry_index) {
      changed.push_back(test_case.input[i]);
    } else if (replacement) {
      changed.push_back(std::move(*replacement));
    }
  }
  calls.push_back(Call{test_case.function, test_case.path,
                       quote_name(test_case.input[entry_index].name) + ": " +
                           std::move(description),
                       write_bundle(changed), std::nullopt, true});
}

std::vector<Call> changed_calls(const CaseFile& test_case) {
  // Add each signature-free change here and in core/cs/Testing/InputMutations.cs.
  std::vector<Call> calls;
  calls.push_back(Call{test_case.function, test_case.path, "no input bundle", {},
                       std::nullopt, true});
  for (std::size_t entry_index = 0; entry_index < test_case.input.size(); ++entry_index) {
    const Entry& entry = test_case.input[entry_index];
    const std::size_t item_size = element_size(entry.type);
    const std::size_t count = entry.data.size() / item_size;

    add_entry_call(calls, test_case, entry_index, "the entry is removed", std::nullopt);

    Entry zero_rows = entry;
    zero_rows.rows = 0;
    zero_rows.data.clear();
    add_entry_call(calls, test_case, entry_index, "the array has 0 rows", zero_rows);

    if (entry.rows >= 2) {
      const std::uint64_t half_rows = entry.rows / 2;
      const std::size_t half_size = checked_data_size(half_rows, entry.cols, item_size);
      Entry half = entry;
      half.rows = half_rows;
      half.data.resize(half_size);
      add_entry_call(calls, test_case, entry_index,
                     "the array has only the first " + std::to_string(half_rows) +
                         " of its " + std::to_string(entry.rows) + " rows",
                     half);
    }

    Entry other_type = entry;
    other_type.type = entry.type == DType::f64 ? DType::i32 : DType::f64;
    other_type.data.assign(checked_data_size(entry.rows, entry.cols,
                                              element_size(other_type.type)),
                           0);
    add_entry_call(calls, test_case, entry_index,
                   "the type is " + std::string(dtype_name(other_type.type)) +
                       " in place of " + std::string(dtype_name(entry.type)) +
                       ", and all values are 0",
                   other_type);

    if (entry.type == DType::i32 && count > 1) {
      for (std::int32_t value : {std::int32_t{-1}, std::int32_t{-2},
                                 std::numeric_limits<std::int32_t>::max()}) {
        Entry all = entry;
        for (std::size_t i = 0; i < count; ++i) {
          append_i32(all.data, i, value);
        }
        add_entry_call(calls, test_case, entry_index,
                       "all values are " + std::to_string(value), all);
      }
      for (std::size_t index : {std::size_t{0}, count - 1}) {
        for (std::int32_t value : {std::int32_t{-1},
                                   std::numeric_limits<std::int32_t>::max()}) {
          Entry one = entry;
          append_i32(one.data, index, value);
          const std::string where = index == 0 ? "the first value is " : "the last value is ";
          add_entry_call(calls, test_case, entry_index,
                         where + std::to_string(value), one);
        }
      }
      Entry larger = entry;
      for (std::size_t i = 0; i < count; ++i) {
        append_i32(larger.data, i, std::bit_cast<std::int32_t>(read_i32_bits(entry.data, i) + 1U));
      }
      add_entry_call(calls, test_case, entry_index, "each value is 1 larger", larger);
    } else if (entry.type == DType::i32 && count == 1) {
      for (std::int32_t value : {std::int32_t{-1}, std::int32_t{0}}) {
        Entry one = entry;
        append_i32(one.data, 0, value);
        add_entry_call(calls, test_case, entry_index,
                       "the value is " + std::to_string(value), one);
      }
      Entry larger = entry;
      append_i32(larger.data, 0,
                 std::bit_cast<std::int32_t>(read_i32_bits(entry.data, 0) + 1U));
      add_entry_call(calls, test_case, entry_index, "the value is 1 larger", larger);
    } else if (entry.type == DType::f64 && count > 0) {
      for (const auto [description, bits] :
           std::array<std::pair<std::string_view, std::uint64_t>, 3>{
               std::pair{"all values are NaN", std::uint64_t{0x7ff8000000000000ULL}},
               std::pair{"all values are +Infinity", std::uint64_t{0x7ff0000000000000ULL}},
               std::pair{"all values are 0", std::uint64_t{0}}}) {
        Entry all = entry;
        for (std::size_t i = 0; i < count; ++i) {
          append_f64(all.data, i, bits);
        }
        add_entry_call(calls, test_case, entry_index, std::string(description), all);
      }
      Entry first = entry;
      append_f64(first.data, 0, 0x7ff8000000000000ULL);
      add_entry_call(calls, test_case, entry_index, "the first value is NaN", first);
    } else if (entry.type == DType::f32 && count > 0) {
      for (const auto [description, bits] :
           std::array<std::pair<std::string_view, std::uint32_t>, 3>{
               std::pair{"all values are NaN", std::uint32_t{0x7fc00000U}},
               std::pair{"all values are +Infinity", std::uint32_t{0x7f800000U}},
               std::pair{"all values are 0", std::uint32_t{0}}}) {
        Entry all = entry;
        for (std::size_t i = 0; i < count; ++i) {
          append_f32(all.data, i, bits);
        }
        add_entry_call(calls, test_case, entry_index, std::string(description), all);
      }
      Entry first = entry;
      append_f32(first.data, 0, 0x7fc00000U);
      add_entry_call(calls, test_case, entry_index, "the first value is NaN", first);
    }
  }
  return calls;
}

std::vector<std::uint8_t> recorded_input_bundle(const CaseFile& test_case) {
  return write_bundle(test_case.input);
}

bool bundle_is_valid(const std::uint8_t* data, std::uint64_t length) {
  if (data == nullptr || length > std::numeric_limits<std::size_t>::max()) {
    return false;
  }
  try {
    (void)parse_bundle(std::span<const std::uint8_t>(
        data, static_cast<std::size_t>(length)));
    return true;
  } catch (const std::exception&) {
    return false;
  }
}

bool contains_bytes(const std::uint8_t* data, std::uint64_t length,
                    std::string_view needle) {
  if (needle.empty() || length > std::numeric_limits<std::size_t>::max()) {
    return false;
  }
  const auto begin = data;
  const auto end = data + static_cast<std::size_t>(length);
  const auto found = std::search(begin, end, needle.begin(), needle.end(),
                                 [](std::uint8_t left, char right) {
                                   return left == static_cast<std::uint8_t>(right);
                                 });
  return found != end;
}

bool write_all(int fd, const void* pointer, std::size_t size) {
  const auto* bytes = static_cast<const std::uint8_t*>(pointer);
  std::size_t offset = 0;
  while (offset < size) {
    const ssize_t written = write(fd, bytes + offset, size - offset);
    if (written < 0) {
      if (errno == EINTR) {
        continue;
      }
      return false;
    }
    if (written == 0) {
      return false;
    }
    offset += static_cast<std::size_t>(written);
  }
  return true;
}

bool read_all(int fd, void* pointer, std::size_t size) {
  auto* bytes = static_cast<std::uint8_t*>(pointer);
  std::size_t offset = 0;
  while (offset < size) {
    const ssize_t count = read(fd, bytes + offset, size - offset);
    if (count < 0) {
      if (errno == EINTR) {
        continue;
      }
      return false;
    }
    if (count == 0) {
      return false;
    }
    offset += static_cast<std::size_t>(count);
  }
  return true;
}

struct WorkerRequest {
  std::uint64_t input_size{};
  std::uint32_t function_size{};
  std::uint32_t expected_error_size{};
  std::uint8_t has_expected_error{};
  std::uint8_t parse_success_bundle{};
  std::uint8_t reserved[6]{};
};

struct Worker {
  pid_t process{-1};
  int request_fd{-1};
  int result_fd{-1};
};

[[noreturn]] void run_worker(int request_fd, int result_fd, const NativeApi& api) {
  for (;;) {
    WorkerRequest request;
    if (!read_all(request_fd, &request, sizeof(request))) {
      close(request_fd);
      close(result_fd);
      _exit(0);
    }
    if (request.function_size == 0 ||
        request.input_size > std::numeric_limits<std::size_t>::max() ||
        (!request.has_expected_error && request.expected_error_size != 0)) {
      _exit(122);
    }

    std::string function(request.function_size, '\0');
    std::string expected_error(request.expected_error_size, '\0');
    std::vector<std::uint8_t> input(static_cast<std::size_t>(request.input_size));
    if (!read_all(request_fd, function.data(), function.size()) ||
        (request.has_expected_error != 0 &&
         !read_all(request_fd, expected_error.data(), expected_error.size())) ||
        !read_all(request_fd, input.data(), input.size())) {
      _exit(122);
    }

    std::uint8_t* output = nullptr;
    std::uint64_t output_length = 0;
    const std::int32_t status = api.call(
        function.c_str(), input.empty() ? nullptr : input.data(), request.input_size,
        &output, &output_length);

    CallResult result;
    result.status = status;
    result.output_read = output != nullptr || output_length == 0;
    for (std::uint64_t i = 0; output != nullptr && i < output_length; ++i) {
      result.checksum = (result.checksum * 1099511628211ULL) ^ output[i];
    }
    if (request.parse_success_bundle != 0 && status == 0) {
      result.bundle_valid = bundle_is_valid(output, output_length) ? 1 : 0;
    }
    if (request.has_expected_error != 0 && output != nullptr) {
      result.error_contains =
          contains_bytes(output, output_length, expected_error) ? 1 : 0;
    }
    api.free(output);

    if (!write_all(result_fd, &result, sizeof(result))) {
      _exit(121);
    }
  }
}

std::string signal_name(int signal_number) {
  switch (signal_number) {
    case SIGABRT:
      return "SIGABRT";
    case SIGBUS:
      return "SIGBUS";
    case SIGFPE:
      return "SIGFPE";
    case SIGILL:
      return "SIGILL";
    case SIGSEGV:
      return "SIGSEGV";
    case SIGKILL:
      return "SIGKILL";
    default:
      return "signal " + std::to_string(signal_number);
  }
}

std::string call_label(const Call& call) {
  return "function " + call.function + ", case file " + call.case_path.generic_string() +
         ", change " + call.change;
}

struct RunResult {
  bool passed{};
  bool timed_out{};
  bool io_error{};
  std::string detail;
};

void close_worker(Worker& worker, bool terminate, int* process_status = nullptr,
                  bool* status_read = nullptr) {
  if (worker.request_fd >= 0) {
    close(worker.request_fd);
    worker.request_fd = -1;
  }
  if (worker.process > 0) {
    if (terminate) {
      (void)kill(worker.process, SIGKILL);
    }
    int status = 0;
    pid_t waited = -1;
    do {
      waited = waitpid(worker.process, &status, 0);
    } while (waited < 0 && errno == EINTR);
    if (waited == worker.process && process_status != nullptr) {
      *process_status = status;
    }
    if (status_read != nullptr) {
      *status_read = waited == worker.process;
    }
    worker.process = -1;
  }
  if (worker.result_fd >= 0) {
    close(worker.result_fd);
    worker.result_fd = -1;
  }
}

bool start_worker(const NativeApi& api, Worker& worker, std::string& error) {
  int request_pipe[2]{};
  int result_pipe[2]{};
  if (pipe(request_pipe) != 0) {
    error = "pipe failed: " + std::string(std::strerror(errno));
    return false;
  }
  if (pipe(result_pipe) != 0) {
    error = "pipe failed: " + std::string(std::strerror(errno));
    close(request_pipe[0]);
    close(request_pipe[1]);
    return false;
  }

  const pid_t process = fork();
  if (process < 0) {
    error = "fork failed: " + std::string(std::strerror(errno));
    close(request_pipe[0]);
    close(request_pipe[1]);
    close(result_pipe[0]);
    close(result_pipe[1]);
    return false;
  }
  if (process == 0) {
    close(request_pipe[1]);
    close(result_pipe[0]);
    run_worker(request_pipe[0], result_pipe[1], api);
  }

  close(request_pipe[0]);
  close(result_pipe[1]);
  worker = Worker{process, request_pipe[1], result_pipe[0]};
  return true;
}

std::string worker_exit_detail(int status, bool status_read) {
  if (!status_read) {
    return "the replay worker stopped before it returned a result";
  }
  if (WIFSIGNALED(status)) {
    return "the process stopped with " + signal_name(WTERMSIG(status));
  }
  const int code = WIFEXITED(status) ? WEXITSTATUS(status) : -1;
  return "the replay worker failed with exit code " + std::to_string(code);
}

bool send_request(int request_fd, const Call& call) {
  if (call.function.size() > std::numeric_limits<std::uint32_t>::max() ||
      (call.expected_error &&
       call.expected_error->size() > std::numeric_limits<std::uint32_t>::max())) {
    return false;
  }
  WorkerRequest request{};
  request.input_size = static_cast<std::uint64_t>(call.input.size());
  request.function_size = static_cast<std::uint32_t>(call.function.size());
  request.expected_error_size = call.expected_error
                                    ? static_cast<std::uint32_t>(call.expected_error->size())
                                    : 0;
  request.has_expected_error = call.expected_error ? 1 : 0;
  request.parse_success_bundle = call.parse_success_bundle ? 1 : 0;
  return write_all(request_fd, &request, sizeof(request)) &&
         write_all(request_fd, call.function.data(), call.function.size()) &&
         (!call.expected_error ||
          write_all(request_fd, call.expected_error->data(), call.expected_error->size())) &&
         write_all(request_fd, call.input.data(), call.input.size());
}

RunResult run_call(const NativeApi& api, Worker& worker, const Call& call,
                   std::chrono::seconds timeout) {
  const auto deadline = std::chrono::steady_clock::now() + timeout;
  if (worker.process <= 0) {
    std::string error;
    if (!start_worker(api, worker, error)) {
      return {false, false, true, error};
    }
  }
  if (!send_request(worker.request_fd, call)) {
    int process_status = 0;
    bool status_read = false;
    close_worker(worker, true, &process_status, &status_read);
    return {false, false, false, worker_exit_detail(process_status, status_read)};
  }

  CallResult result;
  bool has_result = false;
  for (;;) {
    const auto now = std::chrono::steady_clock::now();
    if (now >= deadline) {
      close_worker(worker, true);
      return {false, true, false, "the call did not return within " +
                                     std::to_string(timeout.count()) + " seconds"};
    }
    const auto remaining = std::chrono::ceil<std::chrono::milliseconds>(deadline - now);
    const auto wait_count = std::min<std::int64_t>(remaining.count(), INT_MAX);
    pollfd descriptor{worker.result_fd, static_cast<short>(POLLIN | POLLHUP | POLLERR), 0};
    const int ready = poll(&descriptor, 1, static_cast<int>(wait_count));
    if (ready < 0 && errno == EINTR) {
      continue;
    }
    if (ready < 0) {
      const std::string error = std::strerror(errno);
      close_worker(worker, true);
      return {false, false, true, "poll failed: " + error};
    }
    if (ready == 0) {
      if (std::chrono::steady_clock::now() < deadline) {
        continue;
      }
      close_worker(worker, true);
      return {false, true, false, "the call did not return within " +
                                     std::to_string(timeout.count()) + " seconds"};
    }
    if ((descriptor.revents & POLLNVAL) != 0) {
      close_worker(worker, true);
      return {false, false, true, "poll reported an invalid result pipe"};
    }
    if ((descriptor.revents & (POLLIN | POLLHUP | POLLERR)) != 0) {
      has_result = read_all(worker.result_fd, &result, sizeof(result));
      if (!has_result) {
        int process_status = 0;
        bool status_read = false;
        close_worker(worker, false, &process_status, &status_read);
        return {false, false, false, worker_exit_detail(process_status, status_read)};
      }
      break;
    }
  }

  if (!result.output_read) {
    return {false, false, false, "the native call returned a NULL output with a nonzero length"};
  }

  if (call.expected_error) {
    if (result.status == 0) {
      return {false, false, false,
              "status disagrees: expected a nonzero status, but the call returned status 0"};
    }
    if (!result.error_contains) {
      return {false, false, false, "the error message does not contain the case text"};
    }
    return {true, false, false, {}};
  }

  if (call.parse_success_bundle) {
    if (result.status < 0 || result.status > 4) {
      return {false, false, false, "the call returned invalid status " +
                                      std::to_string(result.status)};
    }
    if (result.status == 0 && !result.bundle_valid) {
      return {false, false, false, "status 0 returned an invalid bundle"};
    }
    return {true, false, false, {}};
  }

  if (result.status != 0) {
    return {false, false, false, "expected status 0, but the call returned status " +
                                    std::to_string(result.status)};
  }
  return {true, false, false, {}};
}

bool load_symbol(void* handle, const char* name, void** result, std::string& error) {
  dlerror();
  *result = dlsym(handle, name);
  if (const char* problem = dlerror(); problem != nullptr) {
    error = problem;
    return false;
  }
  return *result != nullptr;
}

bool open_library(const fs::path& path, NativeApi& api, std::string& error) {
  api.handle = dlopen(path.c_str(), RTLD_NOW | RTLD_LOCAL);
  if (api.handle == nullptr) {
    const char* problem = dlerror();
    error = problem == nullptr ? "dlopen failed" : problem;
    return false;
  }
  void* symbol = nullptr;
  if (!load_symbol(api.handle, "gsp_abi_version", &symbol, error)) {
    return false;
  }
  api.abi_version = reinterpret_cast<AbiVersion>(symbol);
  if (!load_symbol(api.handle, "gsp_call", &symbol, error)) {
    return false;
  }
  api.call = reinterpret_cast<GspCall>(symbol);
  if (!load_symbol(api.handle, "gsp_free", &symbol, error)) {
    return false;
  }
  api.free = reinterpret_cast<GspFree>(symbol);
  if (api.abi_version() != kAbiVersion) {
    error = "the library ABI version is " + std::to_string(api.abi_version()) +
            ", but this program requires " + std::to_string(kAbiVersion);
    return false;
  }
  return true;
}

bool read_cases(const fs::path& folder, std::vector<CaseFile>& cases,
                std::string& error) {
  std::error_code filesystem_error;
  if (!fs::is_directory(folder, filesystem_error) || filesystem_error) {
    error = "cases folder was not found or is not a directory: " + folder.string();
    return false;
  }
  std::vector<fs::path> files;
  fs::recursive_directory_iterator iterator(folder, filesystem_error);
  const fs::recursive_directory_iterator end;
  if (filesystem_error) {
    error = "cannot read cases folder: " + filesystem_error.message();
    return false;
  }
  for (; iterator != end; iterator.increment(filesystem_error)) {
    if (filesystem_error) {
      error = "cannot read cases folder: " + filesystem_error.message();
      return false;
    }
    if (iterator->is_regular_file(filesystem_error) &&
        iterator->path().extension() == ".gspb") {
      files.push_back(iterator->path());
    }
    if (filesystem_error) {
      error = "cannot inspect a file in the cases folder: " + filesystem_error.message();
      return false;
    }
  }
  if (filesystem_error) {
    error = "cannot read cases folder: " + filesystem_error.message();
    return false;
  }
  std::sort(files.begin(), files.end(), [&](const fs::path& left, const fs::path& right) {
    return left.lexically_relative(folder).generic_string() <
           right.lexically_relative(folder).generic_string();
  });
  if (files.empty()) {
    error = "cases folder has no .gspb case file: " + folder.string();
    return false;
  }
  for (const fs::path& path : files) {
    try {
      cases.push_back(read_case(path, folder));
    } catch (const std::exception& exception) {
      error = path.lexically_relative(folder).generic_string() + ": " + exception.what();
      return false;
    }
  }
  return true;
}

void print_summary(std::size_t case_count, std::size_t function_count,
                   std::size_t changed_count, std::size_t failures) {
  std::cerr << "summary: " << case_count << " case files, " << function_count
            << " functions, " << changed_count << " changed inputs, " << failures
            << " failures\n";
}

bool parse_timeout(int argc, char** argv, std::chrono::seconds& timeout) {
  if (argc == 3) {
    return true;
  }
  if (argc != 5 || std::string_view(argv[3]) != "--timeout-seconds") {
    return false;
  }
  const std::string_view value(argv[4]);
  if (value.empty()) {
    return false;
  }
  std::uint64_t seconds = 0;
  for (char digit : value) {
    if (digit < '0' || digit > '9') {
      return false;
    }
    const std::uint64_t next = static_cast<std::uint64_t>(digit - '0');
    if (seconds > (std::numeric_limits<std::uint64_t>::max() - next) / 10U) {
      return false;
    }
    seconds = seconds * 10U + next;
  }
  if (seconds == 0 || seconds > static_cast<std::uint64_t>(
                                  std::chrono::seconds::max().count())) {
    return false;
  }
  timeout = std::chrono::seconds(seconds);
  return true;
}

}

int main(int argc, char** argv) {
  (void)signal(SIGPIPE, SIG_IGN);
  if (argc != 3 && argc != 5) {
    std::cerr << "usage: gsp_case_replay <native library> <cases folder> "
                 "[--timeout-seconds N]\n";
    print_summary(0, 0, 0, 0);
    return 2;
  }
  std::chrono::seconds timeout(120);
  if (!parse_timeout(argc, argv, timeout)) {
    std::cerr << "usage: gsp_case_replay <native library> <cases folder> "
                 "[--timeout-seconds N]\n";
    print_summary(0, 0, 0, 0);
    return 2;
  }

  NativeApi api;
  std::string error;
  if (!open_library(argv[1], api, error)) {
    std::cerr << "cannot load native library: " << error << '\n';
    print_summary(0, 0, 0, 0);
    return 2;
  }

  const fs::path cases_dir(argv[2]);
  std::vector<CaseFile> cases;
  if (!read_cases(cases_dir, cases, error)) {
    std::cerr << "cannot read case files: " << error << '\n';
    print_summary(cases.size(), 0, 0, 0);
    return 2;
  }

  std::set<std::string, std::less<>> functions;
  for (const CaseFile& test_case : cases) {
    functions.insert(test_case.function);
  }
  std::size_t changed_count = 0;
  std::size_t failures = 0;
  Worker worker;
  for (const CaseFile& test_case : cases) {
    const Call recorded{test_case.function, test_case.path, "recorded input",
                        recorded_input_bundle(test_case), test_case.error, false};
    const RunResult recorded_result = run_call(api, worker, recorded, timeout);
    if (!recorded_result.passed) {
      ++failures;
      std::cerr << "FAILED: " << call_label(recorded) << ": "
                << recorded_result.detail << '\n';
    }
    if (recorded_result.io_error) {
      close_worker(worker, true);
      print_summary(cases.size(), functions.size(), changed_count, failures);
      return 2;
    }

    for (const Call& changed : changed_calls(test_case)) {
      const RunResult changed_result = run_call(api, worker, changed, timeout);
      ++changed_count;
      if (!changed_result.passed) {
        ++failures;
        std::cerr << "FAILED: " << call_label(changed) << ": "
                  << changed_result.detail << '\n';
      }
      if (changed_result.io_error) {
        close_worker(worker, true);
        print_summary(cases.size(), functions.size(), changed_count, failures);
        return 2;
      }
    }
  }

  close_worker(worker, false);
  print_summary(cases.size(), functions.size(), changed_count, failures);
  return failures == 0 ? 0 : 1;
}
