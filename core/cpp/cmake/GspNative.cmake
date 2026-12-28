# GeoSharPlus core: the CMake helper for the native library of a plugin.
#
# Usage, in the CMakeLists.txt of the plugin:
#
#   cmake_minimum_required(VERSION 3.21)
#   include(${CMAKE_CURRENT_LIST_DIR}/../core/cpp/cmake/GspNative.cmake)  # before project()
#   project(MyNative LANGUAGES CXX)
#   gsp_add_native(MyNative SOURCES src/a.cpp src/b.cpp)
#
# Include this file before project(). It then sets these defaults:
# - On macOS: CMAKE_OSX_ARCHITECTURES is arm64 and CMAKE_OSX_DEPLOYMENT_TARGET is 12.4.
# - For a single-configuration generator: CMAKE_BUILD_TYPE is Release.
# A value that you set before the include or with -D has priority.
#
# Variables:
# - GSP_CORE_DIR: the core folder. It comes from the location of this file.
# - GSP_CORE_VERSION: the content of core/VERSION.
# - GSP_ARTIFACTS_DIR: the folder that receives the native library (cache variable).
#   The default is ../artifacts/native, relative to the CMakeLists.txt with the include.
# - GSP_SANITIZE: build native code with AddressSanitizer and UndefinedBehaviorSanitizer.
#   It enables assertions with -UNDEBUG. One worker runs calls in order.
#   Successful calls share cache values while it runs. Replay starts a worker
#   with empty caches after a call stops it or times out.
# - GSP_CASES_DIR: the folder with the case files for the sanitizer test.

get_filename_component(GSP_CORE_DIR "${CMAKE_CURRENT_LIST_DIR}/../.." ABSOLUTE)

option(GSP_SANITIZE "Build native code with AddressSanitizer and UndefinedBehaviorSanitizer" OFF)

file(STRINGS "${GSP_CORE_DIR}/VERSION" GSP_CORE_VERSION LIMIT_COUNT 1)
string(STRIP "${GSP_CORE_VERSION}" GSP_CORE_VERSION)
if(NOT GSP_CORE_VERSION MATCHES "^[0-9]+\\.[0-9]+\\.[0-9]+")
  message(FATAL_ERROR "${GSP_CORE_DIR}/VERSION does not start with a version number.")
endif()

# Rhino 8 runs on macOS 12.4 and later.
set(GSP_MACOS_TARGET "12.4")

# CMake sets CMAKE_HOST_APPLE before project().
if(CMAKE_HOST_APPLE)
  if(NOT CMAKE_OSX_ARCHITECTURES)
    set(CMAKE_OSX_ARCHITECTURES "arm64" CACHE STRING
      "The macOS architecture. GeoSharPlus supports only arm64." FORCE)
  endif()
  # CMake reads the environment variable MACOSX_DEPLOYMENT_TARGET in project().
  if(NOT CMAKE_OSX_DEPLOYMENT_TARGET AND NOT DEFINED ENV{MACOSX_DEPLOYMENT_TARGET})
    set(CMAKE_OSX_DEPLOYMENT_TARGET "${GSP_MACOS_TARGET}" CACHE STRING
      "The minimum macOS version of the native library." FORCE)
  endif()
endif()

get_property(_gsp_multi_config GLOBAL PROPERTY GENERATOR_IS_MULTI_CONFIG)
if(NOT _gsp_multi_config AND NOT CMAKE_BUILD_TYPE)
  set(CMAKE_BUILD_TYPE "Release" CACHE STRING "The build type." FORCE)
endif()
unset(_gsp_multi_config)

get_filename_component(_gsp_artifacts "${CMAKE_CURRENT_SOURCE_DIR}/../artifacts/native" ABSOLUTE)
set(GSP_ARTIFACTS_DIR "${_gsp_artifacts}" CACHE PATH
  "The folder that receives the native library.")
unset(_gsp_artifacts)

# gsp_core_settings(<target>)
#
# Gives a target the settings of the core: the include folder, C++20, the warnings and the
# version definition. It adds no source file. gsp_add_core calls this function.
function(gsp_core_settings target)
  target_include_directories(${target} PRIVATE "${GSP_CORE_DIR}/cpp/include")
  target_compile_definitions(${target} PRIVATE "GSP_CORE_VERSION=\"${GSP_CORE_VERSION}\"")
  set_target_properties(${target} PROPERTIES
    CXX_STANDARD 20
    CXX_STANDARD_REQUIRED ON
    CXX_EXTENSIONS OFF)
  if(MSVC)
    target_compile_options(${target} PRIVATE /W4 /EHsc /utf-8)
  else()
    target_compile_options(${target} PRIVATE -Wall -Wextra)
  endif()
endfunction()

# gsp_sanitize(<target>)
#
# Adds the sanitizer compile and link options when GSP_SANITIZE is on.
function(gsp_sanitize target)
  if(NOT GSP_SANITIZE)
    return()
  endif()
  if(MSVC)
    message(FATAL_ERROR
      "GSP_SANITIZE=ON requires AddressSanitizer and UndefinedBehaviorSanitizer. "
      "MSVC does not support this configuration.")
  endif()

  target_compile_options(${target} PRIVATE
    -fsanitize=address,undefined -fno-omit-frame-pointer
    -fno-sanitize-recover=all -g -O1 -UNDEBUG)
  get_target_property(type ${target} TYPE)
  if(NOT type STREQUAL "OBJECT_LIBRARY")
    target_link_options(${target} PRIVATE -fsanitize=address,undefined)
    if(APPLE)
      find_program(GSP_DSYMUTIL NAMES dsymutil)
      if(NOT GSP_DSYMUTIL)
        message(FATAL_ERROR
          "GSP_SANITIZE=ON requires dsymutil on macOS to show source lines in reports.")
      endif()
      add_custom_command(TARGET ${target} POST_BUILD
        COMMAND "${GSP_DSYMUTIL}" "$<TARGET_FILE:${target}>"
        COMMENT "Write debug symbols for sanitizer reports"
        VERBATIM)
    endif()
  endif()
endfunction()

# gsp_add_case_replay()
#
# Adds the standalone program that replays case files through the C ABI.
function(gsp_add_case_replay)
  if(NOT GSP_SANITIZE OR TARGET gsp_case_replay)
    return()
  endif()
  add_executable(gsp_case_replay "${GSP_CORE_DIR}/cpp/tools/case_replay.cpp")
  gsp_core_settings(gsp_case_replay)
  target_link_libraries(gsp_case_replay PRIVATE ${CMAKE_DL_LIBS})
  gsp_sanitize(gsp_case_replay)
endfunction()

# gsp_add_core(<target>)
#
# Adds the core to a target: its C++ sources and the settings of gsp_core_settings.
# gsp_add_native calls this function. Call it directly for a test executable.
#
# A project with many test executables can compile the core one time:
#
#   add_library(my_core OBJECT)
#   gsp_add_core(my_core)
#   add_executable(my_test my_test.cpp $<TARGET_OBJECTS:my_core>)
#   gsp_core_settings(my_test)
#
# Use an OBJECT library for that, not a STATIC library. The linker takes from a static
# library only the object files that other code refers to. It would not take the object
# file with gsp_call, and it would not take an object file that only registers functions.
function(gsp_add_core target)
  gsp_core_settings(${target})
  target_sources(${target} PRIVATE
    "${GSP_CORE_DIR}/cpp/src/bundle.cpp"
    "${GSP_CORE_DIR}/cpp/src/cache.cpp"
    "${GSP_CORE_DIR}/cpp/src/gsp.cpp"
    "${GSP_CORE_DIR}/cpp/src/signature.cpp"
    "${GSP_CORE_DIR}/cpp/src/validation.cpp")
endfunction()

# gsp_add_native(<target> SOURCES <file>...)
#
# Adds the native library of a plugin: a shared library from the given sources and the
# core. The library exports only gsp_abi_version, gsp_call and gsp_free. All
# configurations put the library in GSP_ARTIFACTS_DIR. A normal build adds the
# <target>.exports test. A sanitizer build adds the <target>.sanitize test.
function(gsp_add_native target)
  cmake_parse_arguments(PARSE_ARGV 1 arg "" "" "SOURCES")
  if(arg_UNPARSED_ARGUMENTS OR NOT arg_SOURCES)
    message(FATAL_ERROR "Usage: gsp_add_native(<target> SOURCES <file>...)")
  endif()
  if(APPLE AND NOT "${CMAKE_OSX_ARCHITECTURES}" STREQUAL "arm64")
    message(FATAL_ERROR
      "GeoSharPlus supports only arm64 on macOS, but CMAKE_OSX_ARCHITECTURES is "
      "\"${CMAKE_OSX_ARCHITECTURES}\". Intel Macs are not supported. "
      "Configure again with -DCMAKE_OSX_ARCHITECTURES=arm64.")
  endif()

  add_library(${target} SHARED ${arg_SOURCES})
  gsp_add_core(${target})
  gsp_sanitize(${target})
  # GSP_EXPORTS makes GSP_API export the three C functions.
  target_compile_definitions(${target} PRIVATE GSP_EXPORTS)
  set_target_properties(${target} PROPERTIES
    OUTPUT_NAME "${target}"
    CXX_VISIBILITY_PRESET hidden
    VISIBILITY_INLINES_HIDDEN ON)
  if(APPLE)
    # The linker exports only these symbols, also if a static dependency of the plugin
    # has symbols with default visibility.
    target_link_options(${target} PRIVATE
      "LINKER:-exported_symbol,_gsp_abi_version"
      "LINKER:-exported_symbol,_gsp_call"
      "LINKER:-exported_symbol,_gsp_free")
  endif()

  if(GSP_SANITIZE)
    set(_gsp_ignorelist "${CMAKE_CURRENT_SOURCE_DIR}/sanitizer-ignorelist.txt")
    if(EXISTS "${_gsp_ignorelist}")
      target_compile_options(${target} PRIVATE "-fsanitize-ignorelist=${_gsp_ignorelist}")
      get_target_property(_gsp_sources ${target} SOURCES)
      foreach(_gsp_source IN LISTS _gsp_sources)
        if(NOT _gsp_source MATCHES "^\\$<")
          get_filename_component(_gsp_source_abs "${_gsp_source}" ABSOLUTE
            BASE_DIR "${CMAKE_CURRENT_SOURCE_DIR}")
          set_property(SOURCE "${_gsp_source_abs}" APPEND PROPERTY
            OBJECT_DEPENDS "${_gsp_ignorelist}")
        endif()
      endforeach()
    endif()

    get_filename_component(_gsp_cases "${CMAKE_CURRENT_SOURCE_DIR}/../tests/cases" ABSOLUTE)
    set(GSP_CASES_DIR "${_gsp_cases}" CACHE PATH
      "The folder that contains the case files for the sanitizer test.")
    gsp_add_case_replay()
    add_test(NAME ${target}.sanitize
      COMMAND "$<TARGET_FILE:gsp_case_replay>" "$<TARGET_FILE:${target}>"
        "${GSP_CASES_DIR}" --timeout-seconds 120)
    set_tests_properties(${target}.sanitize PROPERTIES
      ENVIRONMENT
        "ASAN_OPTIONS=abort_on_error=1:symbolize=1;UBSAN_OPTIONS=halt_on_error=1:print_stacktrace=1"
      TIMEOUT 3600)
  else()
    # CMake writes the test only if the project calls enable_testing().
    set(check_arguments "-DGSP_LIBRARY=$<TARGET_FILE:${target}>" "-DGSP_MACOS_TARGET=${GSP_MACOS_TARGET}")
    if(WIN32)
      # dumpbin.exe is in the folder of the MSVC linker.
      get_filename_component(linker_dir "${CMAKE_LINKER}" DIRECTORY)
      find_program(GSP_DUMPBIN NAMES dumpbin HINTS "${linker_dir}"
        DOC "dumpbin.exe. The test <target>.exports uses it.")
      list(APPEND check_arguments "-DGSP_DUMPBIN=${GSP_DUMPBIN}")
    endif()
    add_test(NAME ${target}.exports
      COMMAND "${CMAKE_COMMAND}" ${check_arguments} -P "${GSP_CORE_DIR}/cpp/cmake/CheckExports.cmake")
    set_tests_properties(${target}.exports PROPERTIES SKIP_REGULAR_EXPRESSION "GSP_CHECK_SKIPPED")
  endif()

  # A .dylib is a LIBRARY output and a .dll is a RUNTIME output. The import library of a
  # .dll stays in the build folder.
  set(configs ${CMAKE_CONFIGURATION_TYPES} Debug Release RelWithDebInfo MinSizeRel)
  list(REMOVE_DUPLICATES configs)
  set_target_properties(${target} PROPERTIES
    LIBRARY_OUTPUT_DIRECTORY "${GSP_ARTIFACTS_DIR}"
    RUNTIME_OUTPUT_DIRECTORY "${GSP_ARTIFACTS_DIR}")
  foreach(config IN LISTS configs)
    string(TOUPPER "${config}" config)
    set_target_properties(${target} PROPERTIES
      LIBRARY_OUTPUT_DIRECTORY_${config} "${GSP_ARTIFACTS_DIR}"
      RUNTIME_OUTPUT_DIRECTORY_${config} "${GSP_ARTIFACTS_DIR}")
  endforeach()

endfunction()
