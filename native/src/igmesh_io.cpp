// Mesh file parsing and writing in memory.
#include <algorithm>
#include <array>
#include <charconv>
#include <cctype>
#include <cmath>
#include <cstdint>
#include <cstring>
#include <iomanip>
#include <limits>
#include <locale>
#include <map>
#include <set>
#include <sstream>
#include <stdexcept>
#include <string>
#include <string_view>
#include <unordered_map>
#include <utility>
#include <vector>

#include <igl/boundary_facets.h>
#include <igl/readPLY.h>

#include <gsp/eigen.h>
#include <gsp/gsp.h>

namespace {
using Point = std::array<double, 3>;
using Polygon = std::vector<int32_t>;

struct ParseFailure {
  size_t position;
  std::string reason;
};

[[noreturn]] void fail(size_t position, std::string reason) {
  throw ParseFailure{position, std::move(reason)};
}

bool parse_int(std::string_view token, int64_t& value) {
  if (token.empty()) return false;
  const char* begin = token.data();
  if (*begin == '+') ++begin;
  if (begin == token.data() + token.size()) return false;
  const auto [end, error] = std::from_chars(begin, token.data() + token.size(), value);
  return error == std::errc() && end == token.data() + token.size();
}

bool parse_double(std::string_view token, double& value) {
  if (token.empty()) return false;
  const char* begin = token.data();
  if (*begin == '+') ++begin;
  if (begin == token.data() + token.size()) return false;
#if defined(__cpp_lib_to_chars) && __cpp_lib_to_chars >= 201611L
  const auto [end, error] = std::from_chars(begin, token.data() + token.size(), value);
  return error == std::errc() && end == token.data() + token.size() && std::isfinite(value);
#else
  std::istringstream stream{std::string(token)};
  stream.imbue(std::locale::classic());
  stream >> value;
  return !stream.fail() && stream.peek() == std::char_traits<char>::eof() && std::isfinite(value);
#endif
}

struct Token {
  std::string_view value;
  size_t position;
};

std::vector<Token> line_tokens(std::string_view line, size_t base, bool commas = false) {
  std::vector<Token> result;
  size_t i = 0;
  while (i < line.size()) {
    while (i < line.size() && (std::isspace(static_cast<unsigned char>(line[i])) ||
                               (commas && line[i] == ','))) ++i;
    if (i == line.size() || line[i] == '#') break;
    const size_t start = i;
    while (i < line.size() && !std::isspace(static_cast<unsigned char>(line[i])) &&
           !(commas && (line[i] == ',' || line[i] == '[' || line[i] == ']')) &&
           !(line[i] == '#')) ++i;
    if (i > start) result.push_back({line.substr(start, i - start), base + start});
    if (i < line.size() && (line[i] == '[' || line[i] == ']')) {
      result.push_back({line.substr(i, 1), base + i});
      ++i;
    } else if (i < line.size() && line[i] == '#') {
      break;
    }
  }
  return result;
}

class Lines {
 public:
  explicit Lines(std::string_view text) : text_(text) {}

  bool next(std::string_view& line, size_t& start) {
    if (position_ >= text_.size()) return false;
    start = position_;
    size_t end = text_.find('\n', position_);
    if (end == std::string_view::npos) end = text_.size();
    line = text_.substr(position_, end - position_);
    if (!line.empty() && line.back() == '\r') line.remove_suffix(1);
    position_ = end == text_.size() ? end : end + 1;
    return true;
  }

  bool content(std::string_view& line, size_t& start) {
    while (next(line, start)) {
      const size_t first = line.find_first_not_of(" \t\f\v");
      if (first != std::string_view::npos && line[first] != '#') return true;
    }
    return false;
  }

 private:
  std::string_view text_;
  size_t position_ = 0;
};

class Cursor {
 public:
  explicit Cursor(std::string_view text, size_t base = 0, bool comments = false)
      : text_(text), base_(base), comments_(comments) {}

  bool next(Token& token) {
    skip();
    if (position_ >= text_.size()) return false;
    const size_t start = position_;
    while (position_ < text_.size() && !std::isspace(static_cast<unsigned char>(text_[position_])) &&
           text_[position_] != ',' && text_[position_] != '[' && text_[position_] != ']' &&
           text_[position_] != '{' && text_[position_] != '}') ++position_;
    if (position_ == start) {
      token = {text_.substr(position_, 1), base_ + position_};
      ++position_;
    } else {
      token = {text_.substr(start, position_ - start), base_ + start};
    }
    return true;
  }

  bool next_integer(int64_t& value, size_t* at = nullptr) {
    const size_t saved = position_;
    Token token;
    if (!next(token)) return false;
    if (!parse_int(token.value, value)) {
      position_ = saved;
      return false;
    }
    if (at) *at = token.position;
    return true;
  }

  bool next_number(double& value, size_t* at = nullptr) {
    const size_t saved = position_;
    Token token;
    if (!next(token)) return false;
    if (!parse_double(token.value, value)) {
      position_ = saved;
      return false;
    }
    if (at) *at = token.position;
    return true;
  }

  size_t position() const { return base_ + position_; }

 private:
  void skip() {
    while (position_ < text_.size()) {
      if (std::isspace(static_cast<unsigned char>(text_[position_])) || text_[position_] == ',' ||
          text_[position_] == '[' || text_[position_] == ']' || text_[position_] == '{' ||
          text_[position_] == '}') {
        ++position_;
      } else if (comments_ && text_[position_] == '#') {
        const size_t end = text_.find('\n', position_);
        position_ = end == std::string_view::npos ? text_.size() : end + 1;
      } else {
        break;
      }
    }
  }

  std::string_view text_;
  size_t base_;
  bool comments_;
  size_t position_ = 0;
};

int64_t integer(const Token& token, const char* what) {
  int64_t value = 0;
  if (!parse_int(token.value, value)) fail(token.position, std::string("invalid ") + what);
  return value;
}

double number(const Token& token, const char* what) {
  double value = 0.0;
  if (!parse_double(token.value, value)) fail(token.position, std::string("invalid ") + what);
  return value;
}

Token require_token(Cursor& cursor, const char* what) {
  Token token;
  if (!cursor.next(token)) fail(cursor.position(), std::string("missing ") + what);
  return token;
}

int64_t require_int(Cursor& cursor, const char* what) {
  const Token token = require_token(cursor, what);
  return integer(token, what);
}

double require_double(Cursor& cursor, const char* what) {
  const Token token = require_token(cursor, what);
  return number(token, what);
}

void check_count(int64_t count, size_t file_size, size_t position, const char* what) {
  if (count < 0 || static_cast<uint64_t>(count) > file_size) {
    fail(position, std::string("invalid ") + what + " count");
  }
}

void finish_mesh(const std::vector<Point>& points,
                 const std::vector<Polygon>& polygons,
                 Eigen::MatrixXd& V,
                 Eigen::MatrixXi& F,
                 size_t error_position) {
  if (points.empty()) fail(error_position, "mesh has no vertices");
  if (points.size() > static_cast<size_t>(std::numeric_limits<int32_t>::max())) {
    fail(error_position, "mesh has too many vertices");
  }
  V.resize(static_cast<Eigen::Index>(points.size()), 3);
  for (size_t i = 0; i < points.size(); ++i) {
    for (int axis = 0; axis < 3; ++axis) V(static_cast<Eigen::Index>(i), axis) = points[i][axis];
  }

  Eigen::Index triangle_count = 0;
  for (const Polygon& polygon : polygons) {
    if (polygon.size() < 3) continue;
    for (int32_t index : polygon) {
      if (index < 0 || static_cast<size_t>(index) >= points.size()) {
        fail(error_position, "face index is outside the vertex array");
      }
    }
    triangle_count += static_cast<Eigen::Index>(polygon.size()) - 2;
  }
  if (triangle_count == 0) fail(error_position, "mesh has no faces");
  F.resize(triangle_count, 3);
  Eigen::Index row = 0;
  for (const Polygon& polygon : polygons) {
    for (size_t c = 1; c + 1 < polygon.size(); ++c) {
      F(row, 0) = polygon[0];
      F(row, 1) = polygon[c];
      F(row, 2) = polygon[c + 1];
      ++row;
    }
  }
}

void parse_obj(std::string_view data, Eigen::MatrixXd& V, Eigen::MatrixXi& F) {
  Lines lines(data);
  std::vector<Point> points;
  std::vector<Polygon> faces;
  std::string_view line;
  size_t line_start = 0;
  while (lines.next(line, line_start)) {
    const auto tokens = line_tokens(line, line_start);
    if (tokens.empty()) continue;
    if (tokens[0].value == "v") {
      if (tokens.size() < 4) fail(line_start, "vertex needs three coordinates");
      Point point{number(tokens[1], "vertex coordinate"), number(tokens[2], "vertex coordinate"),
                  number(tokens[3], "vertex coordinate")};
      points.push_back(point);
    } else if (tokens[0].value == "f") {
      if (tokens.size() == 1) fail(tokens[0].position, "OBJ face has no vertices");
      Polygon face;
      for (size_t i = 1; i < tokens.size(); ++i) {
        const std::string_view item = tokens[i].value;
        const size_t slash = item.find('/');
        const std::string_view vertex = item.substr(0, slash);
        const int64_t raw = integer({vertex, tokens[i].position}, "OBJ vertex index");
        if (raw == 0) fail(tokens[i].position, "OBJ vertex index is zero");
        const int64_t index = raw > 0 ? raw - 1 : static_cast<int64_t>(points.size()) + raw;
        if (index < 0 || static_cast<size_t>(index) >= points.size()) {
          fail(tokens[i].position, "OBJ vertex index is outside the vertex array");
        }
        face.push_back(static_cast<int32_t>(index));
      }
      faces.push_back(std::move(face));
    }
  }
  finish_mesh(points, faces, V, F, data.size());
}

void parse_off(std::string_view data, Eigen::MatrixXd& V, Eigen::MatrixXi& F) {
  Lines lines(data);
  std::string_view line;
  size_t line_start = 0;
  if (!lines.content(line, line_start)) fail(0, "missing OFF header");
  auto header = line_tokens(line, line_start);
  if (header.empty() || !(header[0].value.starts_with("OFF") ||
                          header[0].value.starts_with("COFF") ||
                          header[0].value.starts_with("NOFF"))) {
    fail(line_start, "invalid OFF header");
  }
  int64_t vertex_count = 0;
  int64_t face_count = 0;
  bool has_vertex_count = header.size() > 1;
  bool has_face_count = header.size() > 2;
  if (has_vertex_count) {
    vertex_count = integer(header[1], "vertex count");
    if (vertex_count < 0) fail(header[1].position, "negative OFF vertex count");
  }
  if (has_face_count) {
    face_count = integer(header[2], "face count");
    if (face_count < 0) fail(header[2].position, "negative OFF face count");
  }
  if (!has_vertex_count || !has_face_count) {
    if (!lines.content(line, line_start)) fail(data.size(), "missing OFF counts");
    const auto counts = line_tokens(line, line_start);
    if (!has_vertex_count && !counts.empty()) {
      vertex_count = integer(counts[0], "vertex count");
      if (vertex_count < 0) fail(counts[0].position, "negative OFF vertex count");
      has_vertex_count = true;
    }
    if (!has_face_count && counts.size() > 1) {
      face_count = integer(counts[1], "face count");
      if (face_count < 0) fail(counts[1].position, "negative OFF face count");
      has_face_count = true;
    }
    if (!has_vertex_count || !has_face_count) fail(line_start, "missing OFF counts");
  }
  check_count(vertex_count, data.size(), line_start, "vertex");
  check_count(face_count, data.size(), line_start, "face");

  std::vector<Point> points;
  std::vector<Polygon> faces;
  if (static_cast<uint64_t>(vertex_count) > data.size() / 6 ||
      static_cast<uint64_t>(face_count) > data.size() / 2) {
    fail(line_start, "OFF counts exceed the available file data");
  }
  for (int64_t i = 0; i < vertex_count; ++i) {
    if (!lines.content(line, line_start)) fail(data.size(), "missing OFF vertex");
    const auto row = line_tokens(line, line_start);
    if (row.size() < 3) fail(line_start, "OFF vertex needs three coordinates");
    points.push_back({number(row[0], "vertex coordinate"), number(row[1], "vertex coordinate"),
                      number(row[2], "vertex coordinate")});
  }
  for (int64_t i = 0; i < face_count; ++i) {
    if (!lines.content(line, line_start)) fail(data.size(), "missing OFF face");
    const auto row = line_tokens(line, line_start);
    if (row.empty()) fail(line_start, "missing OFF face corner count");
    const int64_t corners = integer(row[0], "face corner count");
    check_count(corners, row.size(), row[0].position, "face corner");
    if (row.size() < static_cast<size_t>(corners + 1)) fail(line_start, "truncated OFF face");
    Polygon face;
    face.reserve(static_cast<size_t>(corners));
    for (int64_t c = 0; c < corners; ++c) {
      const int64_t index = integer(row[static_cast<size_t>(c + 1)], "face index");
      if (index < 0 || index > std::numeric_limits<int32_t>::max()) {
        fail(row[static_cast<size_t>(c + 1)].position, "invalid face index");
      }
      if (index >= static_cast<int64_t>(points.size())) {
        fail(row[static_cast<size_t>(c + 1)].position, "OFF face index is outside the vertex array");
      }
      face.push_back(static_cast<int32_t>(index));
    }
    faces.push_back(std::move(face));
  }
  finish_mesh(points, faces, V, F, line_start);
}

void parse_ascii_stl(std::string_view data, Eigen::MatrixXd& V, Eigen::MatrixXi& F) {
  Lines lines(data);
  std::vector<Point> points;
  std::vector<Polygon> faces;
  std::string_view line;
  size_t start = 0;
  bool facet = false;
  bool loop = false;
  Polygon current;
  while (lines.next(line, start)) {
    const auto tokens = line_tokens(line, start);
    if (tokens.empty()) continue;
    if (tokens[0].value == "facet") {
      if (facet || tokens.size() < 5 || tokens[1].value != "normal") {
        fail(start, "invalid STL facet");
      }
      for (size_t i = 2; i < 5; ++i) (void)number(tokens[i], "facet normal");
      facet = true;
      current.clear();
    } else if (tokens[0].value == "outer") {
      if (!facet || loop || tokens.size() < 2 || tokens[1].value != "loop") fail(start, "invalid STL loop");
      loop = true;
    } else if (tokens[0].value == "vertex") {
      if (!loop || current.size() == 3 || tokens.size() < 4) fail(start, "invalid STL vertex");
      points.push_back({number(tokens[1], "vertex coordinate"), number(tokens[2], "vertex coordinate"),
                        number(tokens[3], "vertex coordinate")});
      current.push_back(static_cast<int32_t>(points.size() - 1));
    } else if (tokens[0].value == "endloop") {
      if (!loop) fail(start, "STL endloop without outer loop");
      loop = false;
    } else if (tokens[0].value == "endfacet") {
      if (!facet || loop || current.size() != 3) fail(start, "STL facet must have three vertices");
      faces.push_back(current);
      facet = false;
    }
  }
  if (facet || loop) fail(data.size(), "truncated STL facet");
  finish_mesh(points, faces, V, F, data.size());
}

void parse_stl(std::string_view data, Eigen::MatrixXd& V, Eigen::MatrixXi& F) {
  constexpr size_t header_size = 80;
  constexpr size_t record_size = 50;
  const bool begins_solid = data.starts_with("solid");
  if (data.size() < header_size + 4) {
    if (begins_solid) return parse_ascii_stl(data, V, F);
    fail(data.size(), "truncated binary STL header");
  }
  uint32_t count = 0;
  std::memcpy(&count, data.data() + header_size, sizeof(count));
  const uint64_t binary_size = header_size + 4ULL + record_size * static_cast<uint64_t>(count);
  if (begins_solid && data.size() != binary_size) return parse_ascii_stl(data, V, F);
  if (data.size() < binary_size || uint64_t{3} * count > uint64_t{std::numeric_limits<int32_t>::max()}) {
    fail(header_size, "truncated or oversized binary STL");
  }
  std::vector<Point> points;
  std::vector<Polygon> faces;
  points.reserve(size_t{3} * count);
  faces.reserve(count);
  for (size_t face = 0; face < count; ++face) {
    const size_t base = header_size + 4 + record_size * face + 12;
    Polygon indices;
    for (size_t corner = 0; corner < 3; ++corner) {
      float xyz[3];
      std::memcpy(xyz, data.data() + base + 12 * corner, sizeof(xyz));
      Point point{xyz[0], xyz[1], xyz[2]};
      if (!std::isfinite(point[0]) || !std::isfinite(point[1]) || !std::isfinite(point[2])) {
        fail(base + 12 * corner, "non-finite binary STL vertex");
      }
      points.push_back(point);
      indices.push_back(static_cast<int32_t>(points.size() - 1));
    }
    faces.push_back(std::move(indices));
  }
  finish_mesh(points, faces, V, F, data.size());
}

size_t find_list(std::string_view data, std::string_view name, size_t from) {
  for (size_t at = data.find(name, from); at != std::string_view::npos;
       at = data.find(name, at + 1)) {
    const bool start = at == 0 || !(std::isalnum(static_cast<unsigned char>(data[at - 1])) || data[at - 1] == '_');
    size_t open = at + name.size();
    while (open < data.size() && std::isspace(static_cast<unsigned char>(data[open]))) ++open;
    if (start && open < data.size() && data[open] == '[') return open + 1;
  }
  return std::string_view::npos;
}

void parse_wrl(std::string_view data, Eigen::MatrixXd& V, Eigen::MatrixXi& F) {
  const size_t points_at = find_list(data, "point", 0);
  if (points_at == std::string_view::npos) fail(0, "missing VRML point list");
  Cursor points_cursor(data.substr(points_at), points_at, false);
  std::vector<Point> points;
  while (true) {
    double x = 0.0;
    if (!points_cursor.next_number(x)) break;
    const double y = require_double(points_cursor, "point coordinate");
    const double z = require_double(points_cursor, "point coordinate");
    points.push_back({x, y, z});
  }
  size_t indices_at = find_list(data, "coordIndex", points_at);
  if (indices_at == std::string_view::npos) fail(points_at, "missing VRML coordIndex list");
  Cursor indices_cursor(data.substr(indices_at), indices_at, false);
  std::vector<Polygon> faces;
  Polygon face;
  int64_t index = 0;
  while (indices_cursor.next_integer(index)) {
    if (index >= 0) {
      if (index > std::numeric_limits<int32_t>::max()) fail(indices_cursor.position(), "invalid VRML face index");
      face.push_back(static_cast<int32_t>(index));
    } else if (!face.empty()) {
      faces.push_back(std::move(face));
      face.clear();
    }
  }
  if (!face.empty()) faces.push_back(std::move(face));
  finish_mesh(points, faces, V, F, data.size());
}

void parse_medit(std::string_view data, Eigen::MatrixXd& V, Eigen::MatrixXi& F) {
  Cursor cursor(data, 0, true);
  Token token = require_token(cursor, "MeshVersionFormatted");
  if (token.value != "MeshVersionFormatted") fail(token.position, "invalid Medit header");
  (void)require_int(cursor, "Medit version");
  std::vector<Point> points;
  std::vector<Polygon> faces;
  std::vector<std::array<int32_t, 4>> tetrahedra;
  while (cursor.next(token)) {
    if (token.value == "End") break;
    if (token.value == "Dimension") {
      const int64_t dimension = require_int(cursor, "dimension");
      if (dimension != 3) fail(token.position, "only 3D Medit meshes are supported");
    } else if (token.value == "Vertices") {
      const int64_t count = require_int(cursor, "vertex count");
      check_count(count, data.size(), cursor.position(), "vertex");
      for (int64_t i = 0; i < count; ++i) {
        Point point{require_double(cursor, "vertex coordinate"), require_double(cursor, "vertex coordinate"),
                    require_double(cursor, "vertex coordinate")};
        (void)require_int(cursor, "vertex reference");
        points.push_back(point);
      }
    } else if (token.value == "Triangles" || token.value == "Quadrilaterals") {
      const bool quad = token.value == "Quadrilaterals";
      const int corners = quad ? 4 : 3;
      const int64_t count = require_int(cursor, "face count");
      check_count(count, data.size(), cursor.position(), "face");
      for (int64_t i = 0; i < count; ++i) {
        Polygon face;
        for (int c = 0; c < corners; ++c) {
          const int64_t one_based = require_int(cursor, "face index");
          if (one_based <= 0 || one_based - 1 > std::numeric_limits<int32_t>::max()) {
            fail(cursor.position(), "invalid Medit face index");
          }
          face.push_back(static_cast<int32_t>(one_based - 1));
        }
        (void)require_int(cursor, "face reference");
        faces.push_back(std::move(face));
      }
    } else if (token.value == "Tetrahedra") {
      const int64_t count = require_int(cursor, "tetrahedron count");
      check_count(count, data.size(), cursor.position(), "tetrahedron");
      for (int64_t i = 0; i < count; ++i) {
        std::array<int32_t, 4> tet{};
        for (int c = 0; c < 4; ++c) {
          const int64_t one_based = require_int(cursor, "tetrahedron index");
          if (one_based <= 0 || one_based - 1 > std::numeric_limits<int32_t>::max()) {
            fail(cursor.position(), "invalid Medit tetrahedron index");
          }
          tet[static_cast<size_t>(c)] = static_cast<int32_t>(one_based - 1);
        }
        (void)require_int(cursor, "tetrahedron reference");
        tetrahedra.push_back(tet);
      }
    } else {
      // Ignore scalar values in Medit sections that do not define the surface mesh.
      double ignored = 0.0;
      while (cursor.next_number(ignored)) {}
    }
  }
  if (!tetrahedra.empty()) {
    Eigen::MatrixXi T(static_cast<Eigen::Index>(tetrahedra.size()), 4);
    for (size_t row = 0; row < tetrahedra.size(); ++row) {
      for (int c = 0; c < 4; ++c) T(static_cast<Eigen::Index>(row), c) = tetrahedra[row][static_cast<size_t>(c)];
    }
    for (Eigen::Index row = 0; row < T.rows(); ++row) {
      for (int c = 0; c < 4; ++c) {
        if (T(row, c) < 0 || static_cast<size_t>(T(row, c)) >= points.size()) {
          fail(data.size(), "Medit tetrahedron index is outside the vertex array");
        }
      }
    }
    // libigl boundary_facets expects one row per tetrahedron with four valid vertex indices.
    Eigen::MatrixXi boundary;
    igl::boundary_facets(T, boundary);
    faces.clear();
    for (Eigen::Index row = 0; row < boundary.rows(); ++row) {
      faces.push_back({boundary(row, 0), boundary(row, 1), boundary(row, 2)});
    }
  }
  finish_mesh(points, faces, V, F, data.size());
}

enum class PlyType { invalid, i8, u8, i16, u16, i32, u32, f32, f64 };
enum class PlyEncoding { ascii, little_endian, big_endian };

struct PlyProperty {
  std::string name;
  PlyType type = PlyType::invalid;
  PlyType count_type = PlyType::invalid;
  size_t position = 0;
  bool is_list = false;
};

struct PlyElement {
  std::string name;
  uint64_t count = 0;
  size_t count_position = 0;
  std::vector<PlyProperty> properties;
};

struct PlyHeader {
  PlyEncoding encoding = PlyEncoding::ascii;
  size_t body_position = 0;
  std::vector<PlyElement> elements;
  size_t vertex_element = std::numeric_limits<size_t>::max();
  size_t face_element = std::numeric_limits<size_t>::max();
  size_t face_property = std::numeric_limits<size_t>::max();
  size_t strip_element = std::numeric_limits<size_t>::max();
  size_t strip_property = std::numeric_limits<size_t>::max();
};

PlyType ply_type(std::string_view name) {
  if (name == "int8" || name == "char") return PlyType::i8;
  if (name == "uint8" || name == "uchar") return PlyType::u8;
  if (name == "int16" || name == "short") return PlyType::i16;
  if (name == "uint16" || name == "ushort") return PlyType::u16;
  if (name == "int32" || name == "int") return PlyType::i32;
  if (name == "uint32" || name == "uint") return PlyType::u32;
  if (name == "float32" || name == "float") return PlyType::f32;
  if (name == "float64" || name == "double") return PlyType::f64;
  return PlyType::invalid;
}

size_t ply_type_size(PlyType type) {
  switch (type) {
    case PlyType::i8: case PlyType::u8: return 1;
    case PlyType::i16: case PlyType::u16: return 2;
    case PlyType::i32: case PlyType::u32: case PlyType::f32: return 4;
    case PlyType::f64: return 8;
    default: return 0;
  }
}

bool ply_integer_type(PlyType type) {
  return type == PlyType::i8 || type == PlyType::u8 || type == PlyType::i16 ||
         type == PlyType::u16 || type == PlyType::i32 || type == PlyType::u32;
}

bool ply_signed_type(PlyType type) {
  return type == PlyType::i8 || type == PlyType::i16 || type == PlyType::i32;
}

uint64_t ply_integer_max(PlyType type) {
  const unsigned bits = static_cast<unsigned>(ply_type_size(type) * 8);
  return ply_signed_type(type) ? ((uint64_t{1} << (bits - 1)) - 1) :
                                 ((uint64_t{1} << bits) - 1);
}

bool parse_ply_float(std::string_view token, double& value) {
  if (token.empty()) return false;
  const char* begin = token.data();
  if (*begin == '+') ++begin;
  if (begin == token.data() + token.size()) return false;
#if defined(__cpp_lib_to_chars) && __cpp_lib_to_chars >= 201611L
  const auto [end, error] = std::from_chars(begin, token.data() + token.size(), value);
  return error == std::errc() && end == token.data() + token.size();
#else
  std::istringstream stream{std::string(token)};
  stream.imbue(std::locale::classic());
  stream >> value;
  return !stream.fail() && stream.peek() == std::char_traits<char>::eof();
#endif
}

void validate_ply_ascii_value(const Token& token, PlyType type) {
  if (ply_integer_type(type)) {
    const int64_t value = integer(token, "PLY integer property");
    const unsigned bits = static_cast<unsigned>(ply_type_size(type) * 8);
    const int64_t minimum = ply_signed_type(type) ?
        -(int64_t{1} << (bits - 1)) : 0;
    const int64_t maximum = static_cast<int64_t>(ply_integer_max(type));
    if (value < minimum || value > maximum) {
      fail(token.position, "PLY integer property is outside its declared type");
    }
    return;
  }
  double value = 0.0;
  if (!parse_ply_float(token.value, value)) fail(token.position, "invalid PLY floating-point property");
  if (type == PlyType::f32 && std::isfinite(value) && !std::isfinite(static_cast<float>(value))) {
    fail(token.position, "PLY float32 property is outside its declared type");
  }
}

int find_ply_property(const PlyElement& element, std::string_view name) {
  for (size_t i = 0; i < element.properties.size(); ++i) {
    if (element.properties[i].name == name) return static_cast<int>(i);
  }
  return -1;
}

PlyHeader parse_ply_header(std::string_view data) {
  PlyHeader header;
  Lines lines(data);
  std::string_view line;
  size_t start = 0;
  if (!lines.next(line, start)) fail(0, "missing PLY header");
  const auto magic = line_tokens(line, start);
  if (magic.empty() || magic[0].value != "ply") fail(start, "invalid PLY magic");

  bool has_format = false;
  size_t current_element = std::numeric_limits<size_t>::max();
  bool ended = false;
  for (int line_count = 0; line_count < 10000 && lines.next(line, start); ++line_count) {
    const auto tokens = line_tokens(line, start);
    if (tokens.empty()) continue;
    if (tokens[0].value == "format") {
      if (tokens.size() < 3) fail(tokens[0].position, "invalid PLY format declaration");
      if (tokens[1].value == "ascii") header.encoding = PlyEncoding::ascii;
      else if (tokens[1].value == "binary_little_endian") header.encoding = PlyEncoding::little_endian;
      else if (tokens[1].value == "binary_big_endian") header.encoding = PlyEncoding::big_endian;
      else fail(tokens[1].position, "unsupported PLY encoding");
      has_format = true;
    } else if (tokens[0].value == "element") {
      if (tokens.size() < 3) fail(tokens[0].position, "invalid PLY element declaration");
      const int64_t count = integer(tokens[2], "PLY element count");
      if (count < 0 || static_cast<uint64_t>(count) > data.size()) {
        fail(tokens[2].position, "invalid or unsafe PLY element count");
      }
      header.elements.push_back({std::string(tokens[1].value), static_cast<uint64_t>(count),
                                 tokens[2].position, {}});
      current_element = header.elements.size() - 1;
    } else if (tokens[0].value == "property") {
      if (current_element == std::numeric_limits<size_t>::max()) {
        fail(tokens[0].position, "PLY property has no element");
      }
      PlyProperty property;
      property.position = tokens[0].position;
      if (tokens.size() >= 2 && tokens[1].value == "list") {
        if (tokens.size() < 5) fail(tokens[0].position, "invalid PLY list property");
        property.is_list = true;
        property.count_type = ply_type(tokens[2].value);
        property.type = ply_type(tokens[3].value);
        property.name = std::string(tokens[4].value);
        if (!ply_integer_type(property.count_type) || ply_type_size(property.count_type) > 4) {
          fail(tokens[2].position, "unsafe PLY list count type for tinyply");
        }
      } else {
        if (tokens.size() < 3) fail(tokens[0].position, "invalid PLY scalar property");
        property.type = ply_type(tokens[1].value);
        property.name = std::string(tokens[2].value);
      }
      if (property.type == PlyType::invalid) fail(tokens[0].position, "unsupported PLY property type");
      auto& properties = header.elements[current_element].properties;
      if (find_ply_property(header.elements[current_element], property.name) >= 0) {
        fail(tokens[0].position, "duplicate PLY property name");
      }
      properties.push_back(std::move(property));
    } else if (tokens[0].value == "end_header") {
      const size_t newline = data.find('\n', start);
      header.body_position = newline == std::string_view::npos ? data.size() : newline + 1;
      ended = true;
      break;
    } else if (tokens[0].value != "comment" && tokens[0].value != "obj_info" &&
               tokens[0].value != "ply") {
      fail(tokens[0].position, "unsupported PLY header field");
    }
  }
  if (!ended) fail(data.size(), "missing PLY end_header");
  if (!has_format) fail(header.body_position, "PLY header has no format declaration");

  for (size_t i = 0; i < header.elements.size(); ++i) {
    if (header.elements[i].name == "vertex" &&
        header.vertex_element == std::numeric_limits<size_t>::max()) header.vertex_element = i;
    if (header.elements[i].name == "face" &&
        header.face_element == std::numeric_limits<size_t>::max()) header.face_element = i;
    if (header.elements[i].name == "tristrips" &&
        header.strip_element == std::numeric_limits<size_t>::max()) header.strip_element = i;
  }
  if (header.vertex_element == std::numeric_limits<size_t>::max()) {
    fail(header.body_position, "PLY header is missing the vertex element");
  }
  const auto& vertices = header.elements[header.vertex_element];
  const int x = find_ply_property(vertices, "x");
  const int y = find_ply_property(vertices, "y");
  const int z = find_ply_property(vertices, "z");
  if (x < 0 || y < 0 || z < 0) {
    fail(header.body_position, "PLY header is missing vertex x, y, or z properties");
  }
  const PlyProperty& px = vertices.properties[static_cast<size_t>(x)];
  const PlyProperty& py = vertices.properties[static_cast<size_t>(y)];
  const PlyProperty& pz = vertices.properties[static_cast<size_t>(z)];
  if (px.is_list || py.is_list || pz.is_list || px.type != py.type || px.type != pz.type) {
    fail(header.body_position, "PLY vertex coordinates must be scalar properties of one type");
  }

  if (header.face_element != std::numeric_limits<size_t>::max()) {
    const auto& faces = header.elements[header.face_element];
    int indices = find_ply_property(faces, "vertex_indices");
    if (indices < 0) indices = find_ply_property(faces, "vertex_index");
    if (indices >= 0) {
      header.face_property = static_cast<size_t>(indices);
      const auto& property = faces.properties[header.face_property];
      if (!property.is_list || !ply_integer_type(property.type)) {
        fail(property.position, "PLY face vertex indices must be an integer list");
      }
    }
  }
  if (header.face_property == std::numeric_limits<size_t>::max() &&
      header.strip_element != std::numeric_limits<size_t>::max()) {
    const auto& strips = header.elements[header.strip_element];
    int indices = find_ply_property(strips, "vertex_indices");
    if (indices < 0) indices = find_ply_property(strips, "vertex_index");
    if (indices >= 0) {
      header.strip_property = static_cast<size_t>(indices);
      const auto& property = strips.properties[header.strip_property];
      if (!property.is_list || !ply_integer_type(property.type)) {
        fail(property.position, "PLY triangle strips must use an integer list");
      }
    }
  }
  if (header.face_property == std::numeric_limits<size_t>::max() &&
      header.strip_property == std::numeric_limits<size_t>::max()) {
    fail(header.body_position, "PLY header is missing a face vertex-index list");
  }
  if (header.strip_property != std::numeric_limits<size_t>::max() &&
      header.elements[header.strip_element].count == 0) {
    fail(header.elements[header.strip_element].count_position, "PLY triangle strips are empty");
  }
  return header;
}

uint64_t ply_ascii_count(const Token& token, PlyType type) {
  const int64_t value = integer(token, "PLY list count");
  if (value < 0 || static_cast<uint64_t>(value) > ply_integer_max(type)) {
    fail(token.position, "invalid or negative PLY list count");
  }
  return static_cast<uint64_t>(value);
}

int64_t ply_binary_integer(std::string_view data, size_t& position, PlyType type,
                           bool big_endian) {
  const size_t width = ply_type_size(type);
  if (!ply_integer_type(type) || width == 0 || width > 4) fail(position, "invalid PLY integer type");
  if (position > data.size() || width > data.size() - position) fail(position, "truncated PLY integer");
  uint64_t raw = 0;
  if (big_endian) {
    for (size_t i = 0; i < width; ++i) raw = (raw << 8) | static_cast<unsigned char>(data[position + i]);
  } else {
    for (size_t i = 0; i < width; ++i) raw |= uint64_t{static_cast<unsigned char>(data[position + i])} << (8 * i);
  }
  position += width;
  const unsigned bits = static_cast<unsigned>(width * 8);
  if (ply_signed_type(type) && (raw & (uint64_t{1} << (bits - 1)))) {
    return static_cast<int64_t>(raw) - static_cast<int64_t>(uint64_t{1} << bits);
  }
  return static_cast<int64_t>(raw);
}

void preflight_ply_payload(std::string_view data, const PlyHeader& header) {
  const bool ascii = header.encoding == PlyEncoding::ascii;
  const bool big_endian = header.encoding == PlyEncoding::big_endian;
  uint64_t face_width = std::numeric_limits<uint64_t>::max();
  uint64_t strip_width = std::numeric_limits<uint64_t>::max();
  if (ascii) {
    Cursor cursor(data.substr(header.body_position), header.body_position, false);
    for (size_t e = 0; e < header.elements.size(); ++e) {
      const auto& element = header.elements[e];
      if (element.count && element.properties.empty()) {
        fail(element.count_position, "PLY element has rows but no properties");
      }
      const uint64_t properties_per_row = std::max<size_t>(1, element.properties.size());
      if (element.count > (data.size() - header.body_position) / properties_per_row) {
        fail(element.count_position, "PLY element count exceeds available payload");
      }
      for (uint64_t row = 0; row < element.count; ++row) {
        for (size_t p = 0; p < element.properties.size(); ++p) {
          const auto& property = element.properties[p];
          const bool face_indices = e == header.face_element && p == header.face_property;
          const bool strip_indices = e == header.strip_element && p == header.strip_property;
          if (property.is_list) {
            const Token count_token = require_token(cursor, "PLY list count");
            const uint64_t count = ply_ascii_count(count_token, property.count_type);
            if (count > data.size() - cursor.position()) {
              fail(count_token.position, "PLY list count exceeds available payload");
            }
            if (face_indices) {
              if (count != 3 && count != 4) fail(count_token.position, "PLY faces must have three or four vertices");
              if (face_width != std::numeric_limits<uint64_t>::max() && face_width != count) {
                fail(count_token.position, "PLY face lists have inconsistent lengths");
              }
              face_width = count;
            }
            if (strip_indices) {
              if (count < 3) fail(count_token.position, "PLY triangle strip is shorter than three vertices");
              if (strip_width != std::numeric_limits<uint64_t>::max() && strip_width != count) {
                fail(count_token.position, "PLY triangle strips have inconsistent lengths");
              }
              strip_width = count;
            }
            for (uint64_t i = 0; i < count; ++i) {
              const Token value = require_token(cursor, "PLY list value");
              validate_ply_ascii_value(value, property.type);
              if (face_indices || strip_indices) {
                const int64_t index = integer(value, "PLY vertex index");
                if (index < (strip_indices ? std::numeric_limits<int32_t>::min() : 0) ||
                    index > std::numeric_limits<int32_t>::max()) {
                  fail(value.position, "PLY vertex index is outside the supported range");
                }
              }
            }
          } else {
            const Token value = require_token(cursor, "PLY property value");
            validate_ply_ascii_value(value, property.type);
            if (e == header.vertex_element && (property.name == "x" || property.name == "y" || property.name == "z")) {
              (void)number(value, "vertex coordinate");
            }
          }
        }
      }
    }
  } else {
    size_t cursor = header.body_position;
    for (size_t e = 0; e < header.elements.size(); ++e) {
      const auto& element = header.elements[e];
      uint64_t minimum_record_size = 0;
      for (const auto& property : element.properties) {
        minimum_record_size += ply_type_size(property.is_list ? property.count_type : property.type);
      }
      if (element.count && minimum_record_size == 0) {
        fail(element.count_position, "PLY element has rows but no readable properties");
      }
      if (minimum_record_size && element.count > (data.size() - cursor) / minimum_record_size) {
        fail(element.count_position, "PLY element count exceeds available payload");
      }
      for (uint64_t row = 0; row < element.count; ++row) {
        for (size_t p = 0; p < element.properties.size(); ++p) {
          const auto& property = element.properties[p];
          const bool face_indices = e == header.face_element && p == header.face_property;
          const bool strip_indices = e == header.strip_element && p == header.strip_property;
          if (property.is_list) {
            const size_t count_position = cursor;
            const int64_t raw_count = ply_binary_integer(data, cursor, property.count_type, big_endian);
            if (raw_count < 0) fail(count_position, "invalid or negative PLY list count");
            const uint64_t count = static_cast<uint64_t>(raw_count);
            const size_t value_width = ply_type_size(property.type);
            if (value_width == 0 || count > (data.size() - cursor) / value_width) {
              fail(count_position, "PLY list count exceeds available payload");
            }
            if (face_indices) {
              if (count != 3 && count != 4) fail(count_position, "PLY faces must have three or four vertices");
              if (face_width != std::numeric_limits<uint64_t>::max() && face_width != count) {
                fail(count_position, "PLY face lists have inconsistent lengths");
              }
              face_width = count;
            }
            if (strip_indices) {
              if (count < 3) fail(count_position, "PLY triangle strip is shorter than three vertices");
              if (strip_width != std::numeric_limits<uint64_t>::max() && strip_width != count) {
                fail(count_position, "PLY triangle strips have inconsistent lengths");
              }
              strip_width = count;
            }
            if (face_indices || strip_indices) {
              for (uint64_t i = 0; i < count; ++i) {
                const size_t value_position = cursor;
                const int64_t index = ply_binary_integer(data, cursor, property.type, big_endian);
                if (index < (strip_indices ? std::numeric_limits<int32_t>::min() : 0) ||
                    index > std::numeric_limits<int32_t>::max()) {
                  fail(value_position, "PLY vertex index is outside the supported range");
                }
              }
            } else {
              cursor += static_cast<size_t>(count * value_width);
            }
          } else {
            const size_t width = ply_type_size(property.type);
            if (width == 0 || width > data.size() - cursor) {
              fail(cursor, "truncated PLY property value");
            }
            cursor += width;
          }
        }
      }
    }
  }
}

void parse_ply(std::string_view data, Eigen::MatrixXd& V, Eigen::MatrixXi& F) {
  const PlyHeader header = parse_ply_header(data);
  preflight_ply_payload(data, header);
  class MemoryBuffer : public std::streambuf {
   public:
    explicit MemoryBuffer(std::string_view bytes) {
      char* first = const_cast<char*>(bytes.data());
      setg(first, first, first + bytes.size());
    }

   protected:
    pos_type seekoff(off_type offset, std::ios_base::seekdir direction,
                     std::ios_base::openmode mode) override {
      if ((mode & std::ios_base::in) == 0) return pos_type(off_type(-1));
      const off_type length = static_cast<off_type>(egptr() - eback());
      off_type base = 0;
      if (direction == std::ios_base::beg) base = 0;
      else if (direction == std::ios_base::cur) base = static_cast<off_type>(gptr() - eback());
      else if (direction == std::ios_base::end) base = length;
      else return pos_type(off_type(-1));
      if (offset < -base || offset > length - base) return pos_type(off_type(-1));
      const off_type target = base + offset;
      setg(eback(), eback() + target, egptr());
      return pos_type(target);
    }

    pos_type seekpos(pos_type position, std::ios_base::openmode mode) override {
      return seekoff(off_type(position), std::ios_base::beg, mode);
    }
  } buffer(data);
  std::istream stream(&buffer);
  Eigen::MatrixXi E, FD, ED;
  Eigen::MatrixXd N, UV, VD;
  std::vector<std::string> Vheader, Fheader, Eheader, comments;
  // libigl reads the mesh; the memory preflight protects tinyply's header and list buffers.
  try {
    if (!igl::readPLY(stream, V, F, E, N, UV, VD, Vheader, FD, Fheader, ED, Eheader, comments)) {
      const auto offset = stream.tellg();
      fail(offset < 0 ? header.body_position : static_cast<size_t>(offset), "libigl rejected PLY data");
    }
  } catch (const ParseFailure&) {
    throw;
  } catch (const std::exception& error) {
    fail(header.body_position, std::string("libigl rejected PLY data: ") + error.what());
  }
  if (V.rows() == 0 || V.cols() != 3 || F.rows() == 0 || (F.cols() != 3 && F.cols() != 4) ||
      !V.allFinite() || F.minCoeff() < 0 || F.maxCoeff() >= V.rows()) {
    fail(header.body_position, "PLY mesh is not a finite triangle or quad mesh");
  }
}

// libigl readMSH supports Gmsh 2.0 through 2.2, 3D coordinates, 8-byte doubles,
// 4-byte ints, triangles and tetrahedra. This in-memory reader keeps those checks.
int msh_nodes(int type) {
  switch (type) {
    case 1: return 2; case 2: return 3; case 3: return 4; case 4: return 4;
    case 5: return 8; case 6: return 6; case 7: return 5;
    case 8: return 3; case 9: return 6; case 10: return 9; case 11: return 10;
    case 12: return 27; case 13: return 18; case 14: return 14; case 15: return 1;
    default: return 0;
  }
}

void append_msh_element(int type, const std::vector<int32_t>& nodes,
                        std::vector<Polygon>& triangles,
                        std::vector<std::array<int32_t, 4>>& tetrahedra) {
  if (type == 2) triangles.push_back({nodes[0], nodes[1], nodes[2]});
  if (type == 4) tetrahedra.push_back({nodes[0], nodes[1], nodes[2], nodes[3]});
}

void parse_msh(std::string_view data, Eigen::MatrixXd& V, Eigen::MatrixXi& F) {
  const size_t header = data.find("$MeshFormat");
  if (header == std::string_view::npos) fail(0, "missing $MeshFormat");
  const size_t format_line = data.find('\n', header);
  if (format_line == std::string_view::npos) fail(data.size(), "truncated MeshFormat");
  const size_t format_end = data.find('\n', format_line + 1);
  const size_t format_len = format_end == std::string_view::npos ? data.size() - format_line - 1 : format_end - format_line - 1;
  const auto format_tokens = line_tokens(data.substr(format_line + 1, format_len), format_line + 1);
  if (format_tokens.size() < 3) fail(format_line + 1, "invalid MeshFormat record");
  double version = number(format_tokens[0], "MSH version");
  const int64_t binary = integer(format_tokens[1], "MSH file type");
  const int64_t data_size = integer(format_tokens[2], "MSH data size");
  if (version < 2.0 || version > 2.2 || (binary != 0 && binary != 1) || data_size != 8) {
    fail(format_line + 1, "libigl supports MSH versions 2.0 to 2.2, type 0 or 1, and 8-byte data");
  }
  size_t section_start = format_end == std::string_view::npos ? data.size() : format_end + 1;
  if (binary == 1) {
    while (section_start < data.size() &&
           std::isspace(static_cast<unsigned char>(data[section_start]))) ++section_start;
    int32_t marker = 0;
    if (section_start + sizeof(marker) > data.size()) fail(section_start, "truncated binary MSH endian marker");
    std::memcpy(&marker, data.data() + section_start, sizeof(marker));
    if (marker != 1) fail(section_start, "MSH file has different endianness");
    section_start += sizeof(marker);
  }
  const size_t end_format = data.find("$EndMeshFormat", section_start);
  if (end_format == std::string_view::npos) fail(section_start, "missing $EndMeshFormat");
  section_start = end_format + std::string_view("$EndMeshFormat").size();

  std::vector<Point> points;
  std::vector<Polygon> triangles;
  std::vector<std::array<int32_t, 4>> tetrahedra;
  std::unordered_map<int32_t, int32_t> vertex_by_id;
  const size_t nodes_at = data.find("$Nodes", section_start);
  if (nodes_at == std::string_view::npos) fail(section_start, "missing $Nodes");
  size_t cursor = nodes_at + 6;
  auto skip_ws = [&]() { while (cursor < data.size() && std::isspace(static_cast<unsigned char>(data[cursor]))) ++cursor; };
  auto skip_line_break = [&]() {
    if (cursor < data.size() && data[cursor] == '\r') ++cursor;
    if (cursor < data.size() && data[cursor] == '\n') { ++cursor; return; }
    fail(cursor, "missing MSH record line break");
  };
  auto read_ascii_i32 = [&]() -> int32_t {
    skip_ws();
    const size_t start = cursor;
    while (cursor < data.size() && !std::isspace(static_cast<unsigned char>(data[cursor]))) ++cursor;
    int64_t value = 0;
    if (!parse_int(data.substr(start, cursor - start), value) || value < std::numeric_limits<int32_t>::min() || value > std::numeric_limits<int32_t>::max()) {
      fail(start, "invalid MSH integer");
    }
    return static_cast<int32_t>(value);
  };
  auto read_ascii_double = [&]() -> double {
    skip_ws();
    const size_t start = cursor;
    while (cursor < data.size() && !std::isspace(static_cast<unsigned char>(data[cursor]))) ++cursor;
    double value = 0.0;
    if (!parse_double(data.substr(start, cursor - start), value)) fail(start, "invalid MSH coordinate");
    return value;
  };
  int32_t node_count = 0;
  if (binary == 0) {
    node_count = read_ascii_i32();
    check_count(node_count, data.size(), cursor, "MSH node");
    for (int32_t i = 0; i < node_count; ++i) {
      const int32_t id = read_ascii_i32();
      const int32_t index = static_cast<int32_t>(points.size());
      if (id <= 0 || !vertex_by_id.emplace(id, index).second) fail(cursor, "invalid or duplicate MSH node id");
      points.push_back({read_ascii_double(), read_ascii_double(), read_ascii_double()});
    }
  } else {
    node_count = read_ascii_i32();
    check_count(node_count, data.size(), cursor, "MSH node");
    skip_line_break();
    const uint64_t bytes_needed = static_cast<uint64_t>(node_count) * 28;
    if (bytes_needed > data.size() - cursor) fail(cursor, "truncated binary MSH nodes");
    for (int32_t i = 0; i < node_count; ++i) {
      int32_t id = 0;
      double xyz[3];
      std::memcpy(&id, data.data() + cursor, sizeof(id)); cursor += sizeof(id);
      std::memcpy(xyz, data.data() + cursor, sizeof(xyz)); cursor += sizeof(xyz);
      const int32_t index = static_cast<int32_t>(points.size());
      if (id <= 0 || !vertex_by_id.emplace(id, index).second) fail(cursor - 28, "invalid or duplicate MSH node id");
      points.push_back({xyz[0], xyz[1], xyz[2]});
      if (!std::isfinite(xyz[0]) || !std::isfinite(xyz[1]) || !std::isfinite(xyz[2])) fail(cursor - 24, "non-finite MSH coordinate");
    }
  }
  const size_t end_nodes = data.find("$EndNodes", cursor);
  if (end_nodes == std::string_view::npos) fail(cursor, "missing $EndNodes");
  const size_t elements_at = data.find("$Elements", end_nodes);
  if (elements_at == std::string_view::npos) fail(end_nodes, "missing $Elements");
  cursor = elements_at + 9;
  const int32_t element_count = read_ascii_i32();
  check_count(element_count, data.size(), cursor, "MSH element");
  if (binary == 0) {
    for (int32_t e = 0; e < element_count; ++e) {
      const int32_t id = read_ascii_i32(); (void)id;
      const int32_t type = read_ascii_i32();
      const int32_t tags = read_ascii_i32();
      const int nodes_per = msh_nodes(type);
      if (tags < 0 || nodes_per <= 0) fail(cursor, "unsupported MSH element type");
      for (int32_t t = 0; t < tags; ++t) (void)read_ascii_i32();
      std::vector<int32_t> nodes;
      nodes.reserve(static_cast<size_t>(nodes_per));
      for (int n = 0; n < nodes_per; ++n) {
        const int32_t idn = read_ascii_i32();
        const auto found = vertex_by_id.find(idn);
        if (found == vertex_by_id.end()) fail(cursor, "MSH element references a missing node");
        nodes.push_back(found->second);
      }
      append_msh_element(type, nodes, triangles, tetrahedra);
    }
  } else {
    skip_line_break();
    int32_t elements_read = 0;
    while (elements_read < element_count) {
      if (data.size() - cursor < 3 * sizeof(int32_t)) fail(cursor, "truncated binary MSH element block");
      int32_t type = 0, block_count = 0, tags = 0;
      std::memcpy(&type, data.data() + cursor, 4); cursor += 4;
      std::memcpy(&block_count, data.data() + cursor, 4); cursor += 4;
      std::memcpy(&tags, data.data() + cursor, 4); cursor += 4;
      const int nodes_per = msh_nodes(type);
      if (block_count <= 0 || tags < 0 || nodes_per <= 0 || block_count > element_count - elements_read) fail(cursor - 12, "invalid binary MSH element block");
      const uint64_t record_size = uint64_t{4} *
                                   (uint64_t{1} + static_cast<uint64_t>(tags) +
                                    static_cast<uint64_t>(nodes_per));
      const uint64_t remaining = static_cast<uint64_t>(data.size() - cursor);
      if (record_size > remaining / static_cast<uint64_t>(block_count)) {
        fail(cursor, "truncated binary MSH elements");
      }
      for (int32_t e = 0; e < block_count; ++e) {
        int32_t id = 0; std::memcpy(&id, data.data() + cursor, 4); cursor += 4; (void)id;
        for (int32_t t = 0; t < tags; ++t) cursor += 4;
        std::vector<int32_t> nodes; nodes.reserve(static_cast<size_t>(nodes_per));
        for (int n = 0; n < nodes_per; ++n) {
          int32_t idn = 0; std::memcpy(&idn, data.data() + cursor, 4); cursor += 4;
          const auto found = vertex_by_id.find(idn);
          if (found == vertex_by_id.end()) fail(cursor - 4, "MSH element references a missing node");
          nodes.push_back(found->second);
        }
        append_msh_element(type, nodes, triangles, tetrahedra);
      }
      elements_read += block_count;
    }
  }
  const size_t end_elements = data.find("$EndElements", cursor);
  if (end_elements == std::string_view::npos) fail(cursor, "missing $EndElements");
  if (!tetrahedra.empty() && triangles.empty()) {
    Eigen::MatrixXi T(static_cast<Eigen::Index>(tetrahedra.size()), 4);
    for (size_t r = 0; r < tetrahedra.size(); ++r) {
      for (int c = 0; c < 4; ++c) T(static_cast<Eigen::Index>(r), c) = tetrahedra[r][static_cast<size_t>(c)];
    }
    // libigl boundary_facets expects one row per tetrahedron with four valid vertex indices.
    Eigen::MatrixXi boundary;
    igl::boundary_facets(T, boundary);
    for (Eigen::Index r = 0; r < boundary.rows(); ++r) triangles.push_back({boundary(r, 0), boundary(r, 1), boundary(r, 2)});
  }
  finish_mesh(points, triangles, V, F, data.size());
}

std::string normalized_format(std::string format) {
  std::transform(format.begin(), format.end(), format.begin(), [](unsigned char c) {
    return static_cast<char>(std::tolower(c));
  });
  if (!format.empty() && format.front() == '.') format.erase(format.begin());
  return format;
}

void read_mesh(std::string_view bytes, const std::string& format, Eigen::MatrixXd& V, Eigen::MatrixXi& F) {
  if (format == "obj") parse_obj(bytes, V, F);
  else if (format == "off") parse_off(bytes, V, F);
  else if (format == "stl") parse_stl(bytes, V, F);
  else if (format == "wrl") parse_wrl(bytes, V, F);
  else if (format == "mesh") parse_medit(bytes, V, F);
  else if (format == "ply") parse_ply(bytes, V, F);
  else if (format == "msh") parse_msh(bytes, V, F);
  else throw gsp::Error("read_mesh: unsupported format \"" + format + "\".");
}

void add_point(std::ostringstream& stream, const Eigen::MatrixXd& V, int32_t v) {
  stream << V(v, 0) << ' ' << V(v, 1) << ' ' << V(v, 2);
}

std::string write_mesh(const Eigen::MatrixXd& V, const Eigen::MatrixXi& F, const std::string& format) {
  std::ostringstream stream;
  stream.imbue(std::locale::classic());
  stream << std::setprecision(std::numeric_limits<double>::max_digits10);
  if (format == "obj") {
    for (Eigen::Index v = 0; v < V.rows(); ++v) stream << "v " << V(v, 0) << ' ' << V(v, 1) << ' ' << V(v, 2) << '\n';
    for (Eigen::Index f = 0; f < F.rows(); ++f) stream << "f " << F(f, 0) + 1 << ' ' << F(f, 1) + 1 << ' ' << F(f, 2) + 1 << '\n';
  } else if (format == "off") {
    stream << "OFF\n" << V.rows() << ' ' << F.rows() << " 0\n";
    for (Eigen::Index v = 0; v < V.rows(); ++v) stream << V(v, 0) << ' ' << V(v, 1) << ' ' << V(v, 2) << '\n';
    for (Eigen::Index f = 0; f < F.rows(); ++f) stream << "3 " << F(f, 0) << ' ' << F(f, 1) << ' ' << F(f, 2) << '\n';
  } else if (format == "ply") {
    stream << "ply\nformat ascii 1.0\nelement vertex " << V.rows()
           << "\nproperty double x\nproperty double y\nproperty double z\nelement face " << F.rows()
           << "\nproperty list uchar int vertex_indices\nend_header\n";
    for (Eigen::Index v = 0; v < V.rows(); ++v) stream << V(v, 0) << ' ' << V(v, 1) << ' ' << V(v, 2) << '\n';
    for (Eigen::Index f = 0; f < F.rows(); ++f) stream << "3 " << F(f, 0) << ' ' << F(f, 1) << ' ' << F(f, 2) << '\n';
  } else if (format == "stl") {
    stream << "solid igmesh\n";
    for (Eigen::Index f = 0; f < F.rows(); ++f) {
      const Eigen::RowVector3d a = V.row(F(f, 0));
      const Eigen::RowVector3d b = V.row(F(f, 1));
      const Eigen::RowVector3d c = V.row(F(f, 2));
      Eigen::RowVector3d normal = (b - a).cross(c - a);
      const double length = normal.norm();
      if (length > 0.0 && std::isfinite(length)) normal /= length;
      else normal.setZero();
      stream << " facet normal " << normal.x() << ' ' << normal.y() << ' ' << normal.z()
             << "\n  outer loop\n   vertex "; add_point(stream, V, F(f, 0));
      stream << "\n   vertex "; add_point(stream, V, F(f, 1));
      stream << "\n   vertex "; add_point(stream, V, F(f, 2));
      stream << "\n  endloop\n endfacet\n";
    }
    stream << "endsolid igmesh\n";
  } else if (format == "wrl") {
    stream << "#VRML V2.0 utf8\nShape { geometry IndexedFaceSet { coord Coordinate { point [\n";
    for (Eigen::Index v = 0; v < V.rows(); ++v) stream << V(v, 0) << ' ' << V(v, 1) << ' ' << V(v, 2) << ",\n";
    stream << "] } coordIndex [\n";
    for (Eigen::Index f = 0; f < F.rows(); ++f) stream << F(f, 0) << ' ' << F(f, 1) << ' ' << F(f, 2) << " -1,\n";
    stream << "] } }\n";
  } else if (format == "mesh") {
    stream << "MeshVersionFormatted 1\nDimension 3\nVertices\n" << V.rows() << '\n';
    for (Eigen::Index v = 0; v < V.rows(); ++v) stream << V(v, 0) << ' ' << V(v, 1) << ' ' << V(v, 2) << " 1\n";
    stream << "Triangles\n" << F.rows() << '\n';
    for (Eigen::Index f = 0; f < F.rows(); ++f) stream << F(f, 0) + 1 << ' ' << F(f, 1) + 1 << ' ' << F(f, 2) + 1 << " 1\n";
    stream << "End\n";
  } else {
    throw gsp::Error("write_mesh: unsupported format \"" + format + "\".");
  }
  if (!stream) throw gsp::Error("write_mesh: failed to encode format \"" + format + "\".");
  return stream.str();
}
}  // namespace

// Reads an in-memory mesh file. Replaces IGM_read_triangle_mesh. v2 takes file bytes and a format,
// not a system path; it reports the malformed byte position to the caller.
GSP_FUNCTION("igmesh.read_mesh", in, out,
             gsp::input("data", gsp::u8).cols(1),
             gsp::input_string("format"),
             gsp::output_mesh()) {
  const auto input_data = in.u8("data");
  std::string format = normalized_format(in.str("format"));
  std::string_view bytes;
  if (input_data.rows > 0) {
    bytes = std::string_view(reinterpret_cast<const char*>(input_data.data), input_data.rows);
  }
  Eigen::MatrixXd V;
  Eigen::MatrixXi F;
  try {
    read_mesh(bytes, format, V, F);
  } catch (const ParseFailure& error) {
    throw gsp::Error("read_mesh: invalid " + format + " data at byte " +
                     std::to_string(error.position) + ": " + error.reason + ".");
  }
  gsp::add_mesh(out, V, F);
}

// Writes mesh bytes for the requested format. Replaces IGM_write_triangle_mesh. v2 returns bytes
// to C# through in-memory serializers; the signature splits input quads into triangles.
GSP_FUNCTION("igmesh.write_mesh", in, out,
             gsp::input_mesh().triangles(),
             gsp::input_string("format"),
             gsp::output("data", gsp::u8).cols(1)) {
  const auto mesh = gsp::read_mesh(in);
  const Eigen::MatrixXd V = gsp::to_eigen<Eigen::MatrixXd>(mesh.V);
  const Eigen::MatrixXi F = gsp::to_eigen<Eigen::MatrixXi>(mesh.F);
  const std::string format = normalized_format(in.str("format"));
  const std::string data = write_mesh(V, F, format);
  out.add_u8("data", reinterpret_cast<const uint8_t*>(data.data()), data.size(), 1);
}
