#pragma once

#include <map>
#include <optional>
#include <string>
#include <string_view>
#include <unordered_map>
#include <vector>

#include "gsp/gsp.h"

namespace gsp::detail {

// Core-only access to output names that native functions must not write.
struct WriterAccess {
  static void append_warnings(Writer& writer);
  static void echo_entry(Writer& writer, const Reader::Entry& entry);
};

enum class ArrayRole : uint8_t { Single, RaggedValues, RaggedOffsets, MeshVertices, MeshFaces };

struct ArrayTarget {
  bool input = true;
  size_t slot = 0;
};

struct ArraySlot {
  std::string name;
  size_t parameter = 0;
  ArrayRole role = ArrayRole::Single;
  std::optional<ArrayTarget> rows_target;
  std::optional<ArrayTarget> index_target;
};

struct Signature {
  std::vector<Param> inputs;
  std::vector<Param> outputs;
  std::vector<ArraySlot> input_slots;
  std::vector<ArraySlot> output_slots;
  std::unordered_map<std::string, size_t> input_by_name;
  std::unordered_map<std::string, size_t> output_by_name;
};

struct InputBindings {
  std::vector<const Reader::Entry*> slots;
};

std::vector<std::string> compile_signature(std::string_view function,
                                           std::vector<Param> parameters,
                                           Signature& signature);

bool validate_input(const Signature& signature,
                    const Reader& input,
                    InputBindings& bindings,
                    std::string& failure);
bool validate_output(const Signature& signature,
                     const std::vector<Reader::Entry>& output,
                     const InputBindings& inputs,
                     std::string& failure);

std::string describe_functions(
    const std::vector<std::pair<std::string_view, const Signature*>>& functions);

bool declares_input(const Signature& signature, std::string_view name);
std::string undeclared_input_message(const Signature& signature, std::string_view name);
void attach_signature(Reader& reader, const Signature* signature);
bool validated_mesh(const Reader& reader, std::string_view prefix);
bool validated_ragged(const Reader& reader, std::string_view name);

}
