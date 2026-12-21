# GeoSharPlus core: checks a native library after the build. Run it in script mode:
#
#   cmake -DGSP_LIBRARY=<file> [-DGSP_MACOS_TARGET=12.4] [-DGSP_DUMPBIN=<dumpbin.exe>]
#         -P CheckExports.cmake
#
# The check fails if the library does not export exactly these symbols: gsp_abi_version,
# gsp_call and gsp_free. On macOS it also fails if the library is not for arm64 only, or
# if its minimum macOS version is higher than GSP_MACOS_TARGET.
cmake_minimum_required(VERSION 3.21)

set(expected gsp_abi_version gsp_call gsp_free)

if(NOT GSP_MACOS_TARGET)
  set(GSP_MACOS_TARGET "12.4")
endif()
if(NOT GSP_LIBRARY)
  message(FATAL_ERROR "Set GSP_LIBRARY to the path of the native library.")
endif()
if(NOT EXISTS "${GSP_LIBRARY}")
  message(FATAL_ERROR "${GSP_LIBRARY} does not exist. Build the library first.")
endif()

# Runs a command and returns its output. Stops if the command fails.
function(gsp_run output_variable)
  execute_process(COMMAND ${ARGN}
    OUTPUT_VARIABLE output
    ERROR_VARIABLE error
    RESULT_VARIABLE result)
  if(NOT result EQUAL 0)
    list(JOIN ARGN " " command)
    message(FATAL_ERROR "This command failed (${result}): ${command}\n${error}")
  endif()
  set(${output_variable} "${output}" PARENT_SCOPE)
endfunction()

# Returns the symbol names in the output of a tool. `pattern` is a regular expression for
# one line. Its first group is the symbol name.
function(gsp_symbols output_variable text pattern)
  string(REPLACE ";" "\\;" text "${text}")
  string(REGEX REPLACE "\r?\n" ";" lines "${text}")
  set(symbols "")
  foreach(line IN LISTS lines)
    if(line MATCHES "${pattern}")
      list(APPEND symbols "${CMAKE_MATCH_1}")
    endif()
  endforeach()
  set(${output_variable} "${symbols}" PARENT_SCOPE)
endfunction()

if(CMAKE_HOST_APPLE)
  find_program(GSP_NM nm REQUIRED)
  find_program(GSP_OTOOL otool REQUIRED)
  find_program(GSP_LIPO lipo REQUIRED)

  # A line of "nm -gU" has the form "<address> <type> _<name>".
  gsp_run(output "${GSP_NM}" -gU "${GSP_LIBRARY}")
  gsp_symbols(exports "${output}" "^[0-9A-Fa-f]+ +[A-Za-z] +_?(.+)$")

  gsp_run(output "${GSP_LIPO}" -archs "${GSP_LIBRARY}")
  string(STRIP "${output}" architectures)
  if(NOT architectures STREQUAL "arm64")
    message(FATAL_ERROR
      "${GSP_LIBRARY} has the architectures \"${architectures}\". It must be arm64 only.")
  endif()

  # A current library has LC_BUILD_VERSION. An old library has LC_VERSION_MIN_MACOSX.
  gsp_run(output "${GSP_OTOOL}" -l "${GSP_LIBRARY}")
  if(output MATCHES "LC_BUILD_VERSION[^L]*minos ([0-9.]+)")
    set(minimum "${CMAKE_MATCH_1}")
  elseif(output MATCHES "LC_VERSION_MIN_MACOSX[^L]*version ([0-9.]+)")
    set(minimum "${CMAKE_MATCH_1}")
  else()
    message(FATAL_ERROR "${GSP_LIBRARY} does not record a minimum macOS version.")
  endif()
  if(minimum VERSION_GREATER GSP_MACOS_TARGET)
    message(FATAL_ERROR
      "${GSP_LIBRARY} needs macOS ${minimum}. It must run on macOS ${GSP_MACOS_TARGET}. "
      "Set CMAKE_OSX_DEPLOYMENT_TARGET to ${GSP_MACOS_TARGET} or lower.")
  endif()
  set(details "arm64, minimum macOS ${minimum}")
elseif(CMAKE_HOST_WIN32)
  if(NOT GSP_DUMPBIN OR NOT EXISTS "${GSP_DUMPBIN}")
    message(STATUS "GSP_CHECK_SKIPPED: dumpbin.exe was not found. The export check did not run.")
    return()
  endif()
  # An export line of "dumpbin /exports" has the form "<ordinal> <hint> <RVA> <name>".
  gsp_run(output "${GSP_DUMPBIN}" /nologo /exports "${GSP_LIBRARY}")
  gsp_symbols(exports "${output}" "^ +[0-9]+ +[0-9A-Fa-f]+ +[0-9A-Fa-f]+ +([^ ]+)")
  set(details "checked with dumpbin")
else()
  message(STATUS "GSP_CHECK_SKIPPED: the export check supports only macOS and Windows.")
  return()
endif()

list(REMOVE_DUPLICATES exports)
list(SORT exports)
set(unexpected ${exports})
list(REMOVE_ITEM unexpected ${expected})
set(missing "")
foreach(symbol IN LISTS expected)
  if(NOT symbol IN_LIST exports)
    list(APPEND missing "${symbol}")
  endif()
endforeach()

if(unexpected OR missing)
  list(JOIN exports ", " exports_text)
  list(JOIN unexpected ", " unexpected_text)
  list(JOIN missing ", " missing_text)
  message(FATAL_ERROR
    "${GSP_LIBRARY} must export exactly gsp_abi_version, gsp_call and gsp_free.\n"
    "  exports:    ${exports_text}\n"
    "  unexpected: ${unexpected_text}\n"
    "  missing:    ${missing_text}")
endif()
message(STATUS "OK: ${GSP_LIBRARY} exports only gsp_abi_version, gsp_call, gsp_free (${details})")
