#include "GeoSharPlusCPP/Extensions/igMesh/MeshFileReader.h"

#include <algorithm>
#include <array>
#include <cctype>
#include <charconv>
#include <climits>
#include <cstdint>
#include <cstring>
#include <filesystem>
#include <fstream>
#include <locale>
#include <sstream>
#include <string>
#include <string_view>
#include <system_error>
#include <utility>
#include <vector>

#include <igl/boundary_facets.h>
#include <igl/readOBJ.h>
#include <igl/readPLY.h>
#include <igl/read_triangle_mesh.h>

// libigl's own readers for OFF, STL, WRL and Medit files trust the counts a file states, scan
// into fixed-size buffers without a width limit, and loop forever at some unexpected ends of
// file. The readers below parse those formats from memory instead, so malformed input ends in
// "false" rather than a crash, a hang or an allocation sized by a corrupt header.

namespace GeoSharPlusCPP::igMesh {
namespace {

using Point = std::array<double, 3>;
using Polygon = std::vector<int>;

// The whole file; false if it cannot be read (for instance a directory).
bool readFileBytes(const char* filename, std::string& data) {
  std::ifstream file(filename, std::ios::binary | std::ios::ate);
  if (!file) {
    return false;
  }
  const std::streamoff size = file.tellg();
  if (size < 0) {
    return false;
  }
  data.resize(static_cast<size_t>(size));
  file.seekg(0);
  return size == 0 || static_cast<bool>(file.read(data.data(), size));
}

// Converts a whole token, independent of the process locale. Uses std::from_chars where the
// standard library implements it for floating point, and otherwise (older libc++, as on some
// macOS toolchains) a stream in the classic locale. Defining GEOSHARPLUS_STREAM_NUMBER_PARSING
// selects the stream path anywhere, so that it can be tested.
bool parseNumber(std::string_view token, double& value) {
  if (!token.empty() && token.front() == '+') {
    token.remove_prefix(1);
  }
#if defined(__cpp_lib_to_chars) && __cpp_lib_to_chars >= 201611L && \
    !defined(GEOSHARPLUS_STREAM_NUMBER_PARSING)
  const char* end = token.data() + token.size();
  const auto [ptr, ec] = std::from_chars(token.data(), end, value);
  return ec == std::errc() && ptr == end;
#else
  thread_local std::istringstream stream = [] {
    std::istringstream s;
    s.imbue(std::locale::classic());
    return s;
  }();
  stream.clear();
  stream.str(std::string(token));
  stream >> value;
  return !token.empty() && !stream.fail() &&
         stream.peek() == std::istringstream::traits_type::eof();
#endif
}

bool parseNumber(std::string_view token, int& value) {
  if (!token.empty() && token.front() == '+') {
    token.remove_prefix(1);
  }
  const char* end = token.data() + token.size();
  const auto [ptr, ec] = std::from_chars(token.data(), end, value);
  return ec == std::errc() && ptr == end;
}

// How Tokens splits text: commas separate tokens too, '[' ']' '{' '}' are tokens of their own,
// and '#' starts a comment that runs to the end of the line. (Declared outside Tokens because
// clang and GCC reject a nested type's member initializers in a default argument of the class.)
struct TokenRules {
  bool commas = false;
  bool brackets = false;
  bool comments = false;
};

// Whitespace-separated tokens, split according to TokenRules.
class Tokens {
public:
  explicit Tokens(std::string_view text, TokenRules rules = TokenRules())
      : text_(text), rules_(rules) {}

  bool next(std::string_view& token) {
    skipSeparators();
    if (pos_ >= text_.size()) {
      return false;
    }
    const size_t start = pos_;
    if (isBracket(text_[pos_])) {
      ++pos_;
    } else {
      while (pos_ < text_.size() && !isSeparator(text_[pos_]) && !isBracket(text_[pos_]) &&
             !isComment(text_[pos_])) {
        ++pos_;
      }
    }
    token = text_.substr(start, pos_ - start);
    return true;
  }

  template <typename T>
  bool next(T& value) {
    std::string_view token;
    return next(token) && parseNumber(token, value);
  }

  // Reads a number only if the next token is one; otherwise the position stays where it was.
  template <typename T>
  bool nextIfNumber(T& value) {
    const size_t saved = pos_;
    if (next(value)) {
      return true;
    }
    pos_ = saved;
    return false;
  }

  [[nodiscard]] size_t position() const {
    return pos_;
  }
  void seek(size_t pos) {
    pos_ = pos;
  }

private:
  bool isSeparator(char c) const {
    return std::isspace(static_cast<unsigned char>(c)) || (rules_.commas && c == ',');
  }
  bool isBracket(char c) const {
    return rules_.brackets && (c == '[' || c == ']' || c == '{' || c == '}');
  }
  bool isComment(char c) const {
    return rules_.comments && c == '#';
  }
  void skipSeparators() {
    while (pos_ < text_.size()) {
      if (isSeparator(text_[pos_])) {
        ++pos_;
      } else if (isComment(text_[pos_])) {
        while (pos_ < text_.size() && text_[pos_] != '\n') {
          ++pos_;
        }
      } else {
        break;
      }
    }
  }

  std::string_view text_;
  TokenRules rules_;
  size_t pos_ = 0;
};

// Lines of text without their line breaks.
class Lines {
public:
  explicit Lines(std::string_view text) : text_(text) {}

  bool next(std::string_view& line) {
    if (pos_ >= text_.size()) {
      return false;
    }
    size_t end = text_.find('\n', pos_);
    if (end == std::string_view::npos) {
      end = text_.size();
    }
    line = text_.substr(pos_, end - pos_);
    if (!line.empty() && line.back() == '\r') {
      line.remove_suffix(1);
    }
    pos_ = end + 1;
    return true;
  }

  // The next line that holds something other than whitespace or a '#' comment.
  bool nextContent(std::string_view& line) {
    while (next(line)) {
      const size_t first = line.find_first_not_of(" \t\f\v");
      if (first != std::string_view::npos && line[first] != '#') {
        return true;
      }
    }
    return false;
  }

private:
  std::string_view text_;
  size_t pos_ = 0;
};

// OFF, NOFF or COFF (matched by prefix, as libigl does): the counts, one vertex per line whose
// first three numbers are its position, then one face per line starting with its corner count.
bool readOff(std::string_view text, std::vector<Point>& V, std::vector<Polygon>& faces) {
  Lines lines(text);
  std::string_view line;
  if (!lines.nextContent(line)) {
    return false;
  }
  Tokens header(line);
  std::string_view kind;
  if (!header.next(kind) ||
      !(kind.starts_with("OFF") || kind.starts_with("COFF") || kind.starts_with("NOFF"))) {
    return false;
  }
  int vertexCount = 0;
  int faceCount = 0;
  if (!header.nextIfNumber(vertexCount)) {  // the counts may also start the next line
    if (!lines.nextContent(line)) {
      return false;
    }
    header = Tokens(line);
    if (!header.next(vertexCount)) {
      return false;
    }
  }
  if (!header.next(faceCount) || vertexCount < 0 || faceCount < 0) {
    return false;
  }

  V.reserve(std::min<size_t>(static_cast<size_t>(vertexCount), text.size() / 6));
  for (int i = 0; i < vertexCount; ++i) {
    Point p{};
    if (!lines.nextContent(line)) {
      return false;
    }
    Tokens numbers(line);
    if (!numbers.next(p[0]) || !numbers.next(p[1]) || !numbers.next(p[2])) {
      return false;
    }
    V.push_back(p);
  }

  faces.reserve(std::min<size_t>(static_cast<size_t>(faceCount), text.size() / 8));
  for (int i = 0; i < faceCount; ++i) {
    if (!lines.nextContent(line)) {
      return false;
    }
    Tokens numbers(line);
    int corners = 0;
    if (!numbers.next(corners) || corners < 0) {
      return false;
    }
    Polygon face;
    for (int c = 0; c < corners; ++c) {  // stops at the end of the line, whatever corners says
      int index = 0;
      if (!numbers.next(index)) {
        return false;
      }
      face.push_back(index);
    }
    faces.push_back(std::move(face));
  }
  return true;
}

bool readAsciiStl(std::string_view text, std::vector<Point>& V, std::vector<Polygon>& faces) {
  Lines lines(text);
  std::string_view line;
  bool inFacet = false;
  bool inLoop = false;
  int corners = 0;
  while (lines.next(line)) {
    Tokens tokens(line);
    std::string_view word;
    if (!tokens.next(word)) {
      continue;
    }
    if (word == "facet") {
      std::string_view label;
      Point normal{};
      if (inFacet || !tokens.next(label) || label != "normal" || !tokens.next(normal[0]) ||
          !tokens.next(normal[1]) || !tokens.next(normal[2])) {
        return false;
      }
      inFacet = true;
      corners = 0;
    } else if (word == "outer") {
      if (!inFacet || inLoop) {
        return false;
      }
      inLoop = true;
    } else if (word == "vertex") {
      Point p{};
      if (!inLoop || corners == 3 || V.size() >= static_cast<size_t>(INT_MAX) ||
          !tokens.next(p[0]) || !tokens.next(p[1]) || !tokens.next(p[2])) {
        return false;
      }
      V.push_back(p);
      ++corners;
    } else if (word == "endloop") {
      if (!inLoop) {
        return false;
      }
      inLoop = false;
    } else if (word == "endfacet") {
      if (!inFacet || inLoop || corners != 3) {
        return false;
      }
      const int first = static_cast<int>(V.size()) - 3;
      faces.push_back({first, first + 1, first + 2});
      inFacet = false;
    }
    // "solid", "endsolid" and any other line between facets carry no geometry.
  }
  return !inFacet;
}

// Binary unless the header starts with "solid" and the size does not match the binary layout
// exactly (libigl's rule). As in libigl, every triangle gets three vertices of its own.
bool readStl(std::string_view data, std::vector<Point>& V, std::vector<Polygon>& faces) {
  constexpr size_t kHeaderSize = 80;
  constexpr size_t kCountSize = 4;
  constexpr size_t kRecordSize = 50;
  const bool solid = data.starts_with("solid");
  if (data.size() < kHeaderSize + kCountSize) {
    return solid && readAsciiStl(data, V, faces);
  }
  std::uint32_t count = 0;
  std::memcpy(&count, data.data() + kHeaderSize, sizeof(count));
  const std::uint64_t binarySize = kHeaderSize + kCountSize + std::uint64_t{kRecordSize} * count;
  if (solid && data.size() != binarySize) {
    return readAsciiStl(data, V, faces);
  }
  if (data.size() < binarySize || std::uint64_t{3} * count > static_cast<std::uint64_t>(INT_MAX)) {
    return false;  // truncated, or too many vertices to index
  }
  V.reserve(size_t{3} * count);
  faces.reserve(count);
  for (size_t i = 0; i < count; ++i) {
    const char* record = data.data() + kHeaderSize + kCountSize + kRecordSize * i;
    for (size_t corner = 0; corner < 3; ++corner) {
      float xyz[3];
      std::memcpy(xyz, record + 12 + 12 * corner, sizeof(xyz));  // after the 12-byte normal
      V.push_back({xyz[0], xyz[1], xyz[2]});
    }
    const int first = static_cast<int>(3 * i);
    faces.push_back({first, first + 1, first + 2});
  }
  return true;
}

// Position just past "<keyword> [" at or after `from` (keyword as a whole word), or npos.
size_t findList(std::string_view text, std::string_view keyword, size_t from) {
  for (size_t at = text.find(keyword, from); at != std::string_view::npos;
       at = text.find(keyword, at + 1)) {
    const bool wordStart =
        at == 0 || !(std::isalnum(static_cast<unsigned char>(text[at - 1])) || text[at - 1] == '_');
    size_t pos = at + keyword.size();
    while (pos < text.size() && std::isspace(static_cast<unsigned char>(text[pos]))) {
      ++pos;
    }
    if (wordStart && pos < text.size() && text[pos] == '[') {
      return pos + 1;
    }
  }
  return std::string_view::npos;
}

// The first IndexedFaceSet of a VRML file: positions from "point [...]", faces from
// "coordIndex [...]" where -1 ends a face (the last one may omit it). Commas count as spaces.
bool readWrl(std::string_view text, std::vector<Point>& V, std::vector<Polygon>& faces) {
  const size_t points = findList(text, "point", 0);
  if (points == std::string_view::npos) {
    return false;
  }
  Tokens tokens(text, {.commas = true, .brackets = true});
  tokens.seek(points);
  while (true) {
    Point p{};
    if (!tokens.nextIfNumber(p[0])) {
      break;  // the closing bracket
    }
    if (!tokens.next(p[1]) || !tokens.next(p[2])) {
      return false;
    }
    V.push_back(p);
  }

  const size_t indices = findList(text, "coordIndex", tokens.position());
  if (indices == std::string_view::npos) {
    return false;
  }
  tokens.seek(indices);
  Polygon face;
  int index = 0;
  while (tokens.nextIfNumber(index)) {
    if (index >= 0) {
      face.push_back(index);
    } else {
      faces.push_back(std::move(face));
      face.clear();
    }
  }
  if (!face.empty()) {
    faces.push_back(std::move(face));
  }
  return true;
}

// Medit .mesh: keyword sections with 1-based indices and a reference number per element. A
// volume mesh yields the boundary of its tetrahedra (as in libigl), a surface mesh its
// triangles and quadrilaterals. Sections without surface geometry are skipped.
bool readMedit(std::string_view text, std::vector<Point>& V, std::vector<Polygon>& faces) {
  Tokens tokens(text, {.comments = true});
  std::string_view keyword;
  int version = 0;
  if (!tokens.next(keyword) || keyword != "MeshVersionFormatted" || !tokens.next(version)) {
    return false;
  }
  // A count is plausible only if the file has room for its numbers, at two bytes each.
  const auto readCount = [&](int numbersPerElement, int& count) {
    return tokens.next(count) && count >= 0 &&
           std::uint64_t{2} * static_cast<std::uint64_t>(numbersPerElement) *
                   static_cast<std::uint64_t>(count) <=
               text.size();
  };
  // Reads `corners` 1-based indices and the reference number of one element.
  const auto readElement = [&](int corners, Polygon& element) {
    element.clear();
    for (int c = 0; c < corners; ++c) {
      int index = 0;
      if (!tokens.next(index) || index < 1) {
        return false;
      }
      element.push_back(index - 1);
    }
    int reference = 0;
    return tokens.next(reference);
  };

  std::vector<std::array<int, 4>> tetrahedra;
  Polygon element;
  while (tokens.next(keyword)) {
    int count = 0;
    if (keyword == "End") {
      break;
    } else if (keyword == "Dimension") {
      int dimension = 0;
      if (!tokens.next(dimension) || dimension != 3) {
        return false;
      }
    } else if (keyword == "Vertices") {
      if (!readCount(4, count)) {
        return false;
      }
      V.reserve(V.size() + static_cast<size_t>(count));
      for (int i = 0; i < count; ++i) {
        Point p{};
        int reference = 0;
        if (!tokens.next(p[0]) || !tokens.next(p[1]) || !tokens.next(p[2]) ||
            !tokens.next(reference)) {
          return false;
        }
        V.push_back(p);
      }
    } else if (keyword == "Triangles" || keyword == "Quadrilaterals") {
      const int corners = keyword == "Triangles" ? 3 : 4;
      if (!readCount(corners + 1, count)) {
        return false;
      }
      for (int i = 0; i < count; ++i) {
        if (!readElement(corners, element)) {
          return false;
        }
        faces.push_back(element);
      }
    } else if (keyword == "Tetrahedra") {
      if (!readCount(5, count)) {
        return false;
      }
      for (int i = 0; i < count; ++i) {
        if (!readElement(4, element)) {
          return false;
        }
        tetrahedra.push_back({element[0], element[1], element[2], element[3]});
      }
    } else {
      // Edges, Corners, Ridges, Normals and the like: skip the numbers that follow.
      double ignored = 0;
      while (tokens.nextIfNumber(ignored)) {
      }
    }
  }

  if (!tetrahedra.empty()) {
    Eigen::MatrixXi T(static_cast<Eigen::Index>(tetrahedra.size()), 4);
    for (size_t i = 0; i < tetrahedra.size(); ++i) {
      for (int c = 0; c < 4; ++c) {
        T(static_cast<Eigen::Index>(i), c) = tetrahedra[i][c];
      }
    }
    Eigen::MatrixXi boundary;
    igl::boundary_facets(T, boundary);
    faces.clear();
    for (Eigen::Index r = 0; r < boundary.rows(); ++r) {
      faces.push_back({boundary(r, 0), boundary(r, 1), boundary(r, 2)});
    }
  }
  return true;
}

bool readObj(const char* filename, std::vector<Point>& V, std::vector<Polygon>& faces) {
  std::vector<std::vector<double>> positions, texCoords, normals;
  std::vector<std::vector<int>> texCoordFaces, normalFaces;
  if (!igl::readOBJ(std::string(filename), positions, texCoords, normals, faces, texCoordFaces,
                    normalFaces)) {
    return false;
  }
  V.reserve(positions.size());
  for (const auto& p : positions) {
    if (p.size() < 3) {
      return false;
    }
    V.push_back({p[0], p[1], p[2]});  // a fourth (w) coordinate is dropped
  }
  return true;
}

// tinyply sizes its buffers from the element counts in a PLY header; reject counts the file
// cannot hold before tinyply reads anything.
bool plyHeaderPlausible(const char* filename) {
  std::ifstream file(filename, std::ios::binary | std::ios::ate);
  if (!file) {
    return false;
  }
  const auto size = static_cast<std::uint64_t>(file.tellg());
  file.seekg(0);
  std::string line;
  if (!std::getline(file, line) || !std::string_view(line).starts_with("ply")) {
    return false;
  }
  for (int n = 0; n < 10000 && std::getline(file, line); ++n) {
    Tokens tokens(line);
    std::string_view word;
    if (!tokens.next(word)) {
      continue;
    }
    if (word == "end_header") {
      return true;
    }
    std::string_view name;
    int count = 0;
    if (word == "element" &&
        (!tokens.next(name) || !tokens.next(count) || count < 0 ||
         static_cast<std::uint64_t>(count) > size)) {
      return false;
    }
  }
  return false;
}

// Splits every polygon into a fan of triangles; polygons with fewer than three corners are
// dropped (libigl's triangulation writes past its output for those).
void toMatrices(const std::vector<Point>& points,
                const std::vector<Polygon>& polygons,
                Eigen::MatrixXd& V,
                Eigen::MatrixXi& F) {
  V.resize(static_cast<Eigen::Index>(points.size()), 3);
  for (size_t i = 0; i < points.size(); ++i) {
    for (int c = 0; c < 3; ++c) {
      V(static_cast<Eigen::Index>(i), c) = points[i][static_cast<size_t>(c)];
    }
  }
  Eigen::Index triangles = 0;
  for (const auto& polygon : polygons) {
    if (polygon.size() >= 3) {
      triangles += static_cast<Eigen::Index>(polygon.size()) - 2;
    }
  }
  F.resize(triangles, 3);
  Eigen::Index row = 0;
  for (const auto& polygon : polygons) {
    for (size_t c = 1; c + 1 < polygon.size(); ++c) {
      F(row, 0) = polygon[0];
      F(row, 1) = polygon[c];
      F(row, 2) = polygon[c + 1];
      ++row;
    }
  }
}

bool isValidMesh(const Eigen::MatrixXd& V, const Eigen::MatrixXi& F) {
  if (V.rows() <= 0 || V.cols() != 3 || !V.allFinite()) {
    return false;
  }
  if (F.rows() <= 0 || (F.cols() != 3 && F.cols() != 4)) {
    return false;
  }
  return F.minCoeff() >= 0 && F.maxCoeff() < V.rows();
}

}  // namespace

bool readMeshFile(const char* filename, Eigen::MatrixXd& V, Eigen::MatrixXi& F) {
  if (!filename) {
    return false;
  }
  try {
    std::string ext = std::filesystem::path(filename).extension().string();
    std::transform(ext.begin(), ext.end(), ext.begin(), [](unsigned char c) {
      return static_cast<char>(std::tolower(c));
    });

    if (ext == ".ply") {
      return plyHeaderPlausible(filename) && igl::readPLY(std::string(filename), V, F) &&
             isValidMesh(V, F);
    }
    if (ext == ".msh") {
      return igl::read_triangle_mesh(filename, V, F) && isValidMesh(V, F);
    }

    std::vector<Point> points;
    std::vector<Polygon> polygons;
    bool read = false;
    if (ext == ".obj") {
      read = readObj(filename, points, polygons);
    } else if (ext == ".off" || ext == ".stl" || ext == ".wrl" || ext == ".mesh") {
      std::string data;
      if (!readFileBytes(filename, data)) {
        return false;
      }
      if (ext == ".off") {
        read = readOff(data, points, polygons);
      } else if (ext == ".stl") {
        read = readStl(data, points, polygons);
      } else if (ext == ".wrl") {
        read = readWrl(data, points, polygons);
      } else {
        read = readMedit(data, points, polygons);
      }
    }
    if (!read) {
      return false;
    }
    toMatrices(points, polygons, V, F);
    return isValidMesh(V, F);
  } catch (...) {
    return false;  // bad_alloc, a throwing libigl reader, or an unconvertible path
  }
}

}  // namespace GeoSharPlusCPP::igMesh
