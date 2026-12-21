// GeoSharPlus core: the function registry, the dispatcher and the C ABI.
// core/SPEC.md sections 2 and 6 are the contract for this file.
#include "gsp/gsp.h"
#include "gsp/cache.h"
#include "signature_internal.h"

#include <algorithm>
#include <bit>
#include <cstdlib>
#include <cstring>
#include <map>
#include <new>

#ifndef GSP_CORE_VERSION
  #define GSP_CORE_VERSION "unknown"
#endif

namespace gsp {
namespace {

std::string quote(std::string_view text) {
  return '"' + std::string(text) + '"';
}

bool is_function_name(std::string_view name) {
  size_t dots = 0;
  size_t length = 0;
  for (const char c : name) {
    if (c == '.') {
      if (length == 0) {
        return false;
      }
      ++dots;
      length = 0;
    } else if ((c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c == '_') {
      ++length;
    } else {
      return false;
    }
  }
  return length > 0 && dots > 0;
}

struct FunctionRecord {
  Function function = nullptr;
  detail::Signature signature;
  bool has_signature = false;
  bool read_input = true;
  bool builtin = false;
};

struct Registry {
  std::map<std::string, FunctionRecord, std::less<>> functions;
  std::vector<std::string> faults;

  Registry();
  void add(const char* name, Function function, SignatureFactory factory);
};

Registry& registry() {
  static Registry instance;
  return instance;
}

bool& registration_failed() {
  static bool failed = false;
  return failed;
}

void builtin_list(const Reader&, Writer& out);
void builtin_info(const Reader&, Writer& out);
void builtin_echo(const Reader& in, Writer& out);
void builtin_describe(const Reader&, Writer& out);
void builtin_clear_caches(const Reader&, Writer& out);

FunctionRecord builtin(Function function, bool read_input) {
  FunctionRecord record;
  record.function = function;
  record.read_input = read_input;
  record.builtin = true;
  return record;
}

Registry::Registry() {
  functions.emplace("gsp.clear_caches", builtin(&builtin_clear_caches, false));
  functions.emplace("gsp.describe", builtin(&builtin_describe, false));
  functions.emplace("gsp.echo", builtin(&builtin_echo, true));
  functions.emplace("gsp.info", builtin(&builtin_info, false));
  functions.emplace("gsp.list", builtin(&builtin_list, false));
}

void Registry::add(const char* name, Function function, SignatureFactory factory) {
  if (name == nullptr || function == nullptr) {
    faults.emplace_back("a registration has a NULL name or a NULL function");
    return;
  }
  bool valid = true;
  if (!is_function_name(name)) {
    faults.push_back("the function name " + quote(name) + " is not valid");
    valid = false;
  } else if (std::string_view(name).starts_with("gsp.")) {
    faults.push_back("the function name " + quote(name) + " uses the reserved prefix \"gsp.\"");
    valid = false;
  } else if (functions.find(name) != functions.end()) {
    faults.push_back("the function name " + quote(name) + " is registered two times");
    valid = false;
  }

  FunctionRecord record;
  record.function = function;
  record.has_signature = true;
  record.read_input = true;
  std::vector<Param> parameters = factory == nullptr ? std::vector<Param>{} : factory();
  std::vector<std::string> signature_faults =
      detail::compile_signature(name, std::move(parameters), record.signature);
  if (!signature_faults.empty()) {
    valid = false;
  }
  faults.insert(faults.end(), signature_faults.begin(), signature_faults.end());
  if (!valid) {
    return;
  }
  functions.emplace(name, std::move(record));
}

void builtin_list(const Reader&, Writer& out) {
  std::string names;
  for (const auto& [name, record] : registry().functions) {
    (void)record;
    names += (names.empty() ? "" : "\n") + name;
  }
  out.add_str("names", names);
}

void builtin_info(const Reader&, Writer& out) {
  out.add_str("core_version", GSP_CORE_VERSION);
  out.add_scalar("abi", kAbiVersion);
  out.add_scalar("bundle_format", static_cast<int32_t>(kBundleFormat));
}

void builtin_echo(const Reader& in, Writer& out) {
  for (const Reader::Entry& entry : in.entries()) {
    detail::WriterAccess::echo_entry(out, entry);
  }
}

void builtin_describe(const Reader&, Writer& out) {
  std::vector<std::pair<std::string_view, const detail::Signature*>> functions;
  for (const auto& [name, record] : registry().functions) {
    if (!record.builtin) {
      functions.emplace_back(name, &record.signature);
    }
  }
  out.add_str("json", detail::describe_functions(functions));
}

// gsp.clear_caches: removes each value from each gsp::Cache of this library. A test calls
// it, so that the result of a call does not depend on the calls before it.
void builtin_clear_caches(const Reader&, Writer& out) {
  out.add_scalar("caches", static_cast<int32_t>(detail::clear_all_caches()));
}

size_t utf8_sequence(std::string_view text) {
  const auto byte = [text](size_t i) { return static_cast<unsigned char>(text[i]); };
  const auto tail = [text, byte](size_t i) {
    return i < text.size() && (byte(i) & 0xC0) == 0x80;
  };
  const unsigned char first = byte(0);
  if (first < 0x80) {
    return 1;
  }
  if (first >= 0xC2 && first <= 0xDF) {
    return tail(1) ? 2 : 0;
  }
  if (first >= 0xE0 && first <= 0xEF && tail(1) && tail(2)) {
    const bool overlong = first == 0xE0 && byte(1) < 0xA0;
    const bool surrogate = first == 0xED && byte(1) > 0x9F;
    return overlong || surrogate ? 0 : 3;
  }
  if (first >= 0xF0 && first <= 0xF4 && tail(1) && tail(2) && tail(3)) {
    const bool overlong = first == 0xF0 && byte(1) < 0x90;
    const bool too_large = first == 0xF4 && byte(1) > 0x8F;
    return overlong || too_large ? 0 : 4;
  }
  return 0;
}

int32_t fail(Status status, std::string message, uint8_t** out, uint64_t* out_len) {
  for (size_t i = 0; i < message.size();) {
    const size_t length = utf8_sequence(std::string_view(message).substr(i));
    if (length == 0) {
      message[i] = '?';
    }
    i += std::max<size_t>(length, 1);
  }
  auto* buffer = static_cast<uint8_t*>(std::malloc(std::max<size_t>(message.size(), 1)));
  if (buffer != nullptr) {
    std::memcpy(buffer, message.data(), message.size());
    *out = buffer;
    *out_len = message.size();
  }
  return static_cast<int32_t>(status);
}

int32_t internal_failure(const char* name,
                         std::string_view prefix,
                         const std::string& message,
                         uint8_t** out,
                         uint64_t* out_len) {
  return fail(Status::InternalError,
              std::string(name) + ": " + std::string(prefix) + message,
              out, out_len);
}

int32_t dispatch(const char* name,
                 const uint8_t* input_bytes,
                 uint64_t input_length,
                 uint8_t** out,
                 uint64_t* out_len) {
  if (name == nullptr) {
    return fail(Status::InternalError, "gsp_call: the function name is NULL", out, out_len);
  }
  const Registry& known = registry();
  if (registration_failed() || !known.faults.empty()) {
    std::string message = "the native library has a registration fault:";
    if (registration_failed()) {
      message += " a registration ran out of memory;";
    }
    for (const std::string& fault : known.faults) {
      message += " " + fault + ";";
    }
    message.pop_back();
    return fail(Status::InternalError, std::move(message), out, out_len);
  }
  const auto found = known.functions.find(std::string_view(name));
  if (found == known.functions.end()) {
    return fail(Status::UnknownFunction,
                "unknown function " + quote(name) + ". Call \"gsp.list\" for the function names.",
                out, out_len);
  }
  const FunctionRecord& record = found->second;

  try {
    Reader reader(record.read_input ? input_bytes : nullptr,
                  record.read_input ? input_length : 0);
    Writer writer;
    detail::InputBindings inputs;
    if (record.has_signature) {
      std::string failure;
      if (!detail::validate_input(record.signature, reader, inputs, failure)) {
        return fail(Status::BadInput, std::string(name) + ": " + failure, out, out_len);
      }
      detail::attach_signature(reader, &record.signature);
    }

    try {
      record.function(reader, writer);
    } catch (const BadInput& error) {
      if (record.has_signature) {
        return internal_failure(name, "the function and its signature disagree: ", error.what(),
                                out, out_len);
      }
      return fail(Status::BadInput, std::string(name) + ": " + error.what(), out, out_len);
    } catch (const WriterError& error) {
      return internal_failure(name, "the function broke its signature: ", error.what(), out, out_len);
    } catch (const Error& error) {
      return fail(Status::FunctionError, std::string(name) + ": " + error.what(), out, out_len);
    } catch (const std::bad_alloc&) {
      return internal_failure(name, "", "out of memory", out, out_len);
    } catch (const std::exception& error) {
      return internal_failure(name, "", std::string("internal error: ") + error.what(), out, out_len);
    } catch (...) {
      return internal_failure(name, "", "internal error: an unknown exception", out, out_len);
    }

    if (record.has_signature) {
      std::string failure;
      if (!detail::validate_output(record.signature, writer.descriptors(), inputs, failure)) {
        return internal_failure(name, "the function broke its signature: ", failure, out, out_len);
      }
    }
    detail::WriterAccess::append_warnings(writer);
    const uint64_t size = writer.byte_size();
    auto* buffer = static_cast<uint8_t*>(std::malloc(size));
    if (buffer == nullptr) {
      return internal_failure(name, "", "out of memory", out, out_len);
    }
    writer.write_to(buffer);
    *out = buffer;
    *out_len = size;
    return static_cast<int32_t>(Status::Ok);
  } catch (const BadInput& error) {
    return fail(Status::BadInput, std::string(name) + ": " + error.what(), out, out_len);
  } catch (const WriterError& error) {
    return internal_failure(name, "the function broke its signature: ", error.what(), out, out_len);
  } catch (const std::bad_alloc&) {
    return internal_failure(name, "", "out of memory", out, out_len);
  } catch (const std::exception& error) {
    return internal_failure(name, "", std::string("internal error: ") + error.what(), out, out_len);
  } catch (...) {
    return internal_failure(name, "", "internal error: an unknown exception", out, out_len);
  }
}

}  // namespace

Registrar::Registrar(const char* name, Function function, SignatureFactory signature) noexcept {
  try {
    registry().add(name, function, signature);
  } catch (...) {
    registration_failed() = true;
  }
}

}  // namespace gsp

extern "C" {

int32_t gsp_abi_version(void) noexcept {
  return gsp::kAbiVersion;
}

int32_t gsp_call(const char* name,
                 const uint8_t* in,
                 uint64_t in_len,
                 uint8_t** out,
                 uint64_t* out_len) noexcept {
  if (out != nullptr) {
    *out = nullptr;
  }
  if (out_len != nullptr) {
    *out_len = 0;
  }
  if (out == nullptr || out_len == nullptr) {
    return static_cast<int32_t>(gsp::Status::InternalError);
  }
  try {
    return gsp::dispatch(name, in, in_len, out, out_len);
  } catch (...) {
    return static_cast<int32_t>(gsp::Status::InternalError);
  }
}

void gsp_free(uint8_t* buffer) noexcept {
  std::free(buffer);
}

}  // extern "C"
