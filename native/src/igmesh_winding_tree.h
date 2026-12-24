#ifndef IGMESH_WINDING_TREE_H
#define IGMESH_WINDING_TREE_H

#include <Eigen/Core>
#include <Eigen/Geometry>

#include <algorithm>
#include <array>
#include <atomic>
#include <cmath>
#include <cstddef>
#include <cstdint>
#include <functional>
#include <future>
#include <limits>
#include <memory>
#include <numbers>
#include <stdexcept>
#include <system_error>
#include <unordered_map>
#include <utility>
#include <vector>

namespace igmesh {

// Builds an exact winding number tree from normalized triangle data.
class WindingTree {
 public:
  WindingTree() = default;

  WindingTree(const Eigen::MatrixXd& vertices, const Eigen::MatrixXi& faces) {
    build(vertices, faces);
  }

  // Replace the tree with one built from V and F.
  void build(const Eigen::MatrixXd& vertices, const Eigen::MatrixXi& faces) {
    if (vertices.cols() != 3 || faces.cols() != 3 || faces.rows() < 1) {
      throw std::invalid_argument("WindingTree needs 3D vertices and triangles.");
    }
    if (vertices.rows() > static_cast<Eigen::Index>(
                              std::numeric_limits<int>::max())) {
      throw std::length_error("WindingTree has too many vertices.");
    }

    vertices_.clear();
    triangles_.clear();
    root_.reset();
    weld_vertices(vertices, faces);
    TaskBudget task_budget;
    root_ = build_node(0, triangles_.size(), task_budget);
    if (!root_->keep_chain) {
      release_chain(*root_);
    }
  }

  // Return the generalized winding number at a normalized point.
  double winding_number(const Eigen::Vector3d& point) const noexcept {
    if (!root_) {
      return 0.0;
    }
    return query(*root_, point);
  }

 private:
  using Vertex = std::array<double, 3>;

  struct Triangle {
    std::array<int, 3> vertex;
    std::size_t original_index;
  };

  struct EdgeCount {
    int first;
    int second;
    std::int64_t count;
  };

  struct Node {
    std::size_t begin = 0;
    std::size_t end = 0;
    Vertex minimum{};
    Vertex maximum{};
    bool leaf = false;
    bool keep_chain = false;
    std::vector<EdgeCount> chain;
    std::unique_ptr<Node> left;
    std::unique_ptr<Node> right;
  };

  struct VertexKey {
    Vertex value;

    bool operator==(const VertexKey& other) const noexcept {
      return value == other.value;
    }
  };

  struct VertexKeyHash {
    std::size_t operator()(const VertexKey& key) const noexcept {
      std::size_t value = 0;
      for (double coordinate : key.value) {
        const std::size_t part = std::hash<double>{}(coordinate);
        value ^= part + static_cast<std::size_t>(0x9e3779b97f4a7c15ULL) +
                 (value << 6) + (value >> 2);
      }
      return value;
    }
  };

  struct TaskBudget {
    std::atomic<unsigned int> active{1};

    bool try_acquire() noexcept {
      unsigned int current = active.load(std::memory_order_relaxed);
      while (current < max_active_tasks) {
        if (active.compare_exchange_weak(current, current + 1,
                                         std::memory_order_relaxed,
                                         std::memory_order_relaxed)) {
          return true;
        }
      }
      return false;
    }

    void release() noexcept {
      active.fetch_sub(1, std::memory_order_relaxed);
    }
  };

  struct TaskRelease {
    TaskBudget& budget;

    ~TaskRelease() {
      budget.release();
    }
  };

  static constexpr std::size_t leaf_triangle_limit = 100;
  static constexpr std::size_t async_child_triangle_limit = 16000;
  static constexpr unsigned int max_active_tasks = 16;

  std::vector<Vertex> vertices_;
  std::vector<Triangle> triangles_;
  std::unique_ptr<Node> root_;

  void weld_vertices(const Eigen::MatrixXd& source_vertices,
                     const Eigen::MatrixXi& faces) {
    const std::size_t source_count =
        static_cast<std::size_t>(source_vertices.rows());
    std::unordered_map<VertexKey, int, VertexKeyHash> index_by_vertex;
    index_by_vertex.reserve(source_count);
    std::vector<int> welded_index(source_count);
    vertices_.reserve(source_count);

    for (Eigen::Index row = 0; row < source_vertices.rows(); ++row) {
      const Vertex value{source_vertices(row, 0), source_vertices(row, 1),
                         source_vertices(row, 2)};
      const VertexKey key{value};
      auto found = index_by_vertex.find(key);
      if (found == index_by_vertex.end()) {
        const int index = static_cast<int>(vertices_.size());
        found = index_by_vertex.emplace(key, index).first;
        vertices_.push_back(value);
      }
      welded_index[static_cast<std::size_t>(row)] = found->second;
    }

    const std::size_t face_count = static_cast<std::size_t>(faces.rows());
    triangles_.resize(face_count);
    for (std::size_t face = 0; face < face_count; ++face) {
      const Eigen::Index row = static_cast<Eigen::Index>(face);
      Triangle triangle{};
      for (Eigen::Index corner = 0; corner < 3; ++corner) {
        const int source_index = faces(row, corner);
        triangle.vertex[static_cast<std::size_t>(corner)] =
            welded_index[static_cast<std::size_t>(source_index)];
      }
      triangle.original_index = face;
      triangles_[face] = triangle;
    }
  }

  const Vertex& vertex(int index) const noexcept {
    return vertices_[static_cast<std::size_t>(index)];
  }

  double barycenter_coordinate(const Triangle& triangle,
                               std::size_t axis) const noexcept {
    const Vertex& first = vertex(triangle.vertex[0]);
    const Vertex& second = vertex(triangle.vertex[1]);
    const Vertex& third = vertex(triangle.vertex[2]);
    return (first[axis] + second[axis] + third[axis]) / 3.0;
  }

  void compute_bounds(Node& node) const noexcept {
    const Triangle& first_triangle = triangles_[node.begin];
    const Vertex& first_vertex = vertex(first_triangle.vertex[0]);
    node.minimum = first_vertex;
    node.maximum = first_vertex;

    for (std::size_t face = node.begin; face < node.end; ++face) {
      for (int index : triangles_[face].vertex) {
        const Vertex& position = vertex(index);
        for (std::size_t axis = 0; axis < 3; ++axis) {
          node.minimum[axis] = std::min(node.minimum[axis], position[axis]);
          node.maximum[axis] = std::max(node.maximum[axis], position[axis]);
        }
      }
    }
  }

  std::size_t split_axis(const Node& node) const noexcept {
    std::size_t axis = 0;
    double longest = node.maximum[0] - node.minimum[0];
    for (std::size_t candidate = 1; candidate < 3; ++candidate) {
      const double extent = node.maximum[candidate] - node.minimum[candidate];
      if (extent > longest) {
        axis = candidate;
        longest = extent;
      }
    }
    return axis;
  }

  static bool edge_less(const EdgeCount& left, const EdgeCount& right) noexcept {
    if (left.first != right.first) {
      return left.first < right.first;
    }
    return left.second < right.second;
  }

  static void add_oriented_edge(std::vector<EdgeCount>& edges, int from,
                                int to) {
    if (from == to) {
      return;
    }
    if (from < to) {
      edges.push_back(EdgeCount{from, to, 1});
    } else {
      edges.push_back(EdgeCount{to, from, -1});
    }
  }

  std::vector<EdgeCount> leaf_chain(std::size_t begin,
                                    std::size_t end) const {
    std::vector<EdgeCount> edges;
    edges.reserve((end - begin) * 3);
    for (std::size_t face = begin; face < end; ++face) {
      const auto& indices = triangles_[face].vertex;
      add_oriented_edge(edges, indices[0], indices[1]);
      add_oriented_edge(edges, indices[1], indices[2]);
      add_oriented_edge(edges, indices[2], indices[0]);
    }

    std::sort(edges.begin(), edges.end(), edge_less);
    std::vector<EdgeCount> chain;
    chain.reserve(edges.size());
    std::size_t index = 0;
    while (index < edges.size()) {
      const int first = edges[index].first;
      const int second = edges[index].second;
      std::int64_t count = 0;
      do {
        count += edges[index].count;
        ++index;
      } while (index < edges.size() && edges[index].first == first &&
               edges[index].second == second);
      if (count != 0) {
        chain.push_back(EdgeCount{first, second, count});
      }
    }
    return chain;
  }

  static std::vector<EdgeCount> merge_chains(
      const std::vector<EdgeCount>& left,
      const std::vector<EdgeCount>& right) {
    std::vector<EdgeCount> merged;
    merged.reserve(left.size() + right.size());
    std::size_t left_index = 0;
    std::size_t right_index = 0;

    while (left_index < left.size() || right_index < right.size()) {
      if (right_index == right.size() ||
          (left_index < left.size() &&
           edge_less(left[left_index], right[right_index]))) {
        merged.push_back(left[left_index]);
        ++left_index;
      } else if (left_index == left.size() ||
                 edge_less(right[right_index], left[left_index])) {
        merged.push_back(right[right_index]);
        ++right_index;
      } else {
        const std::int64_t count = left[left_index].count +
                                   right[right_index].count;
        if (count != 0) {
          merged.push_back(EdgeCount{left[left_index].first,
                                     left[left_index].second, count});
        }
        ++left_index;
        ++right_index;
      }
    }
    return merged;
  }

  static std::size_t cap_cost(const std::vector<EdgeCount>& chain) noexcept {
    if (chain.empty()) {
      return 0;
    }
    const int apex = chain.front().first;
    std::size_t cost = 0;
    for (const EdgeCount& edge : chain) {
      if (edge.first != apex && edge.second != apex) {
        ++cost;
      }
    }
    return cost;
  }

  static void release_chain(Node& node) noexcept {
    std::vector<EdgeCount>().swap(node.chain);
  }

  std::unique_ptr<Node> build_node(std::size_t begin, std::size_t end,
                                   TaskBudget& task_budget) {
    auto node = std::make_unique<Node>();
    node->begin = begin;
    node->end = end;
    compute_bounds(*node);

    const std::size_t count = end - begin;
    if (count <= leaf_triangle_limit) {
      node->leaf = true;
      using Difference = std::vector<Triangle>::difference_type;
      auto first = triangles_.begin() + static_cast<Difference>(begin);
      auto last = triangles_.begin() + static_cast<Difference>(end);
      std::sort(first, last, [](const Triangle& left, const Triangle& right) {
        return left.original_index < right.original_index;
      });
      node->chain = leaf_chain(begin, end);
      node->keep_chain = cap_cost(node->chain) < count;
      return node;
    }

    const std::size_t axis = split_axis(*node);
    const std::size_t middle = begin + count / 2;
    using Difference = std::vector<Triangle>::difference_type;
    auto first = triangles_.begin() + static_cast<Difference>(begin);
    auto middle_iterator = triangles_.begin() + static_cast<Difference>(middle);
    auto last = triangles_.begin() + static_cast<Difference>(end);
    std::nth_element(first, middle_iterator, last,
                     [this, axis](const Triangle& left, const Triangle& right) {
                       const double left_key = barycenter_coordinate(left, axis);
                       const double right_key = barycenter_coordinate(right, axis);
                       if (left_key < right_key) {
                         return true;
                       }
                       if (right_key < left_key) {
                         return false;
                       }
                       return left.original_index < right.original_index;
                     });

    const std::size_t left_count = middle - begin;
    const std::size_t right_count = end - middle;
    const bool can_split = left_count >= async_child_triangle_limit &&
                           right_count >= async_child_triangle_limit &&
                           task_budget.try_acquire();
    if (can_split) {
      std::future<std::unique_ptr<Node>> left_future;
      try {
        left_future = std::async(std::launch::async,
                                 [this, begin, middle, &task_budget] {
                                   TaskRelease release{task_budget};
                                   return build_node(begin, middle, task_budget);
                                 });
      } catch (const std::system_error&) {
        task_budget.release();
      }
      if (left_future.valid()) {
        node->right = build_node(middle, end, task_budget);
        node->left = left_future.get();
      } else {
        node->left = build_node(begin, middle, task_budget);
        node->right = build_node(middle, end, task_budget);
      }
    } else {
      node->left = build_node(begin, middle, task_budget);
      node->right = build_node(middle, end, task_budget);
    }

    node->chain = merge_chains(node->left->chain, node->right->chain);
    node->keep_chain = cap_cost(node->chain) < count;
    if (!node->left->keep_chain) {
      release_chain(*node->left);
    }
    if (!node->right->keep_chain) {
      release_chain(*node->right);
    }
    return node;
  }

  bool outside_bounds(const Node& node,
                      const Eigen::Vector3d& point) const noexcept {
    for (std::size_t axis = 0; axis < 3; ++axis) {
      const double coordinate = point[static_cast<Eigen::Index>(axis)];
      if (coordinate < node.minimum[axis] || coordinate > node.maximum[axis]) {
        return true;
      }
    }
    return false;
  }

  double triangle_solid_angle(int first_index, int second_index,
                              int third_index,
                              const Eigen::Vector3d& point) const noexcept {
    const Vertex& first_vertex = vertex(first_index);
    const Vertex& second_vertex = vertex(second_index);
    const Vertex& third_vertex = vertex(third_index);
    const double ax = first_vertex[0] - point[0];
    const double ay = first_vertex[1] - point[1];
    const double az = first_vertex[2] - point[2];
    const double bx = second_vertex[0] - point[0];
    const double by = second_vertex[1] - point[1];
    const double bz = second_vertex[2] - point[2];
    const double cx = third_vertex[0] - point[0];
    const double cy = third_vertex[1] - point[1];
    const double cz = third_vertex[2] - point[2];
    const double length_a = std::sqrt(ax * ax + ay * ay + az * az);
    const double length_b = std::sqrt(bx * bx + by * by + bz * bz);
    const double length_c = std::sqrt(cx * cx + cy * cy + cz * cz);
    const double dot_ab = ax * bx + ay * by + az * bz;
    const double dot_bc = bx * cx + by * cy + bz * cz;
    const double dot_ca = cx * ax + cy * ay + cz * az;
    // The terms and their sequence are those of igl::solid_angle. For a point in the plane of
    // a triangle the determinant is an exact zero, and its sign selects +pi or -pi. Another
    // sequence gives another sign of zero, and thus another winding number on the surface.
    const double determinant =
        ax * by * cz + bx * cy * az + cx * ay * bz -
        cx * by * az - bx * ay * cz - ax * cy * bz;
    const double denominator =
        length_a * length_b * length_c + dot_bc * length_a +
        dot_ca * length_b + dot_ab * length_c;
    return std::atan2(determinant, denominator) /
           (2.0 * std::numbers::pi_v<double>);
  }

  double direct_leaf_sum(const Node& node,
                         const Eigen::Vector3d& point) const noexcept {
    double sum = 0.0;
    for (std::size_t face = node.begin; face < node.end; ++face) {
      const Triangle& triangle = triangles_[face];
      sum += triangle_solid_angle(triangle.vertex[0], triangle.vertex[1],
                                  triangle.vertex[2], point);
    }
    return sum;
  }

  double direct_sum(const Node& node,
                    const Eigen::Vector3d& point) const noexcept {
    if (node.leaf) {
      return direct_leaf_sum(node, point);
    }
    return direct_sum(*node.left, point) + direct_sum(*node.right, point);
  }

  double fan_sum(const Node& node,
                 const Eigen::Vector3d& point) const noexcept {
    if (node.chain.empty()) {
      return 0.0;
    }
    const int apex = node.chain.front().first;
    double sum = 0.0;
    for (const EdgeCount& edge : node.chain) {
      if (edge.first == apex || edge.second == apex) {
        continue;
      }
      const double angle = triangle_solid_angle(apex, edge.first, edge.second,
                                                point);
      sum += static_cast<double>(edge.count) * angle;
    }
    return sum;
  }

  double query(const Node& node,
               const Eigen::Vector3d& point) const noexcept {
    if (outside_bounds(node, point)) {
      return node.keep_chain ? fan_sum(node, point) : direct_sum(node, point);
    }
    if (node.leaf) {
      return direct_leaf_sum(node, point);
    }
    return query(*node.left, point) + query(*node.right, point);
  }
};

}  // namespace igmesh

#endif  // IGMESH_WINDING_TREE_H
