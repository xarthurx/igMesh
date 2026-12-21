# The native library of igMesh on GeoSharPlus 2.
#
# Build and test:
#   cmake --preset macos && cmake --build --preset macos && ctest --preset macos
# On Windows, use the preset "windows".
# VCPKG_ROOT must name a vcpkg checkout. vcpkg installs Eigen and libigl from vcpkg.json.
cmake_minimum_required(VERSION 3.21)

# Include the helper before project(). It sets the macOS defaults.
include(${CMAKE_CURRENT_LIST_DIR}/../core/cpp/cmake/GspNative.cmake)

project(IgMeshNative LANGUAGES CXX)
enable_testing()

find_package(Eigen3 CONFIG REQUIRED)
find_package(libigl CONFIG REQUIRED)

gsp_add_native(IgMeshNative
  SOURCES
    src/igmesh_normals.cpp
    src/igmesh_scalar.cpp
    src/igmesh_geodesic.cpp
    src/igmesh_sampling.cpp
    src/igmesh_curvature.cpp
    src/igmesh_topology.cpp
    src/igmesh_quad.cpp
    src/igmesh_geometry_queries.cpp
    src/igmesh_io.cpp)
target_link_libraries(IgMeshNative PRIVATE Eigen3::Eigen igl::igl_core)
