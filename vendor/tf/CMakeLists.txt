cmake_minimum_required(VERSION 3.21)
project(tf VERSION 1.5.1 DESCRIPTION "Windows streaming line-oriented text file editor" LANGUAGES CXX)

include(CTest)
include(GNUInstallDirs)

option(TF_WARNINGS_AS_ERRORS "Treat compiler warnings as errors" OFF)
option(TF_ENABLE_MSVC_ANALYZE "Enable MSVC /analyze static analysis" OFF)
option(TF_ENABLE_CLANG_TIDY "Run clang-tidy during compilation" OFF)
option(TF_ENABLE_TESTING "Register tf regression and integration tests" ${BUILD_TESTING})

if(NOT WIN32)
  message(FATAL_ERROR
    "tf is a Windows-native application (Win32 API). Configure a Windows target; on Linux, use the linux-mingw-release preset for a MinGW-w64 cross-build.")
endif()

set(CMAKE_CXX_STANDARD 17)
set(CMAKE_CXX_STANDARD_REQUIRED ON)
set(CMAKE_CXX_EXTENSIONS OFF)
set(CMAKE_EXPORT_COMPILE_COMMANDS ON)

if(NOT DEFINED CMAKE_CONFIGURATION_TYPES AND NOT CMAKE_BUILD_TYPE)
  set(CMAKE_BUILD_TYPE Release CACHE STRING "Build configuration" FORCE)
endif()

configure_file(
  "${CMAKE_CURRENT_SOURCE_DIR}/src/version.h.in"
  "${CMAKE_CURRENT_BINARY_DIR}/generated/tf/version.h"
  @ONLY
)

set(TF_CORE_SOURCES
  src/cli.cpp
  src/codec.cpp
  src/byteio.cpp
  src/line_reader.cpp
  src/line_writer.cpp
  src/source.cpp
  src/fs_win.cpp
  src/lock_win.cpp
  src/atomic_win.cpp
  src/editor.cpp
)

add_library(tf_core STATIC ${TF_CORE_SOURCES})
target_include_directories(tf_core
  PUBLIC
    "${CMAKE_CURRENT_SOURCE_DIR}/src"
    "${CMAKE_CURRENT_BINARY_DIR}/generated"
)
target_compile_definitions(tf_core PUBLIC UNICODE _UNICODE WIN32_LEAN_AND_MEAN NOMINMAX)
target_link_libraries(tf_core PUBLIC ole32)

add_executable(tf src/main.cpp)
target_link_libraries(tf PRIVATE tf_core)
target_compile_definitions(tf PRIVATE UNICODE _UNICODE WIN32_LEAN_AND_MEAN NOMINMAX)
if(WIN32 AND CMAKE_CXX_COMPILER_ID STREQUAL "GNU")
  target_link_options(tf PRIVATE -municode -static -static-libgcc -static-libstdc++)
endif()

foreach(target IN ITEMS tf_core tf)
  target_compile_features(${target} PUBLIC cxx_std_17)
  set_property(TARGET ${target} PROPERTY MSVC_RUNTIME_LIBRARY
    "MultiThreaded$<$<CONFIG:Debug>:Debug>")

  target_compile_options(${target} PRIVATE
    $<$<CXX_COMPILER_ID:MSVC>:/W4>
    $<$<CXX_COMPILER_ID:MSVC>:/permissive->
    $<$<CXX_COMPILER_ID:MSVC>:/utf-8>
    $<$<CXX_COMPILER_ID:MSVC>:/EHsc>
    $<$<CXX_COMPILER_ID:MSVC>:/Zc:__cplusplus>
    $<$<CXX_COMPILER_ID:MSVC>:/Zc:preprocessor>
    $<$<CXX_COMPILER_ID:Clang>:-Wall>
    $<$<CXX_COMPILER_ID:Clang>:-Wextra>
    $<$<CXX_COMPILER_ID:Clang>:-Wpedantic>
    $<$<CXX_COMPILER_ID:GNU>:-Wall>
    $<$<CXX_COMPILER_ID:GNU>:-Wextra>
    $<$<CXX_COMPILER_ID:GNU>:-Wpedantic>
    $<$<AND:$<CXX_COMPILER_ID:MSVC>,$<BOOL:${TF_WARNINGS_AS_ERRORS}>>:/WX>
    $<$<AND:$<NOT:$<CXX_COMPILER_ID:MSVC>>,$<BOOL:${TF_WARNINGS_AS_ERRORS}>>:-Werror>
  )
endforeach()

if(TF_ENABLE_MSVC_ANALYZE)
  if(NOT MSVC)
    message(FATAL_ERROR "TF_ENABLE_MSVC_ANALYZE requires the MSVC compiler")
  endif()
  target_compile_options(tf_core PRIVATE /analyze)
  target_compile_options(tf PRIVATE /analyze)
endif()

if(TF_ENABLE_CLANG_TIDY)
  find_program(TF_CLANG_TIDY_EXE NAMES clang-tidy REQUIRED)
  set_property(TARGET tf_core PROPERTY CXX_CLANG_TIDY "${TF_CLANG_TIDY_EXE}")
  set_property(TARGET tf PROPERTY CXX_CLANG_TIDY "${TF_CLANG_TIDY_EXE}")
endif()

# Binary package: only the executable and user-facing documentation.
install(TARGETS tf RUNTIME DESTINATION .)
install(FILES README.md LICENSE DESTINATION .)
# Give Chinese documents ASCII archive names for broad ZIP/Windows tooling compatibility.
install(FILES 使用手册.md DESTINATION . RENAME MANUAL.zh-CN.md)
install(FILES M3迭代记录.md DESTINATION . RENAME M3-RELEASE-NOTES.md)
install(FILES M3.1-IDE迭代记录.md DESTINATION . RENAME M3.1-RELEASE-NOTES.md)

set(CPACK_PACKAGE_NAME "tf")
set(CPACK_PACKAGE_VENDOR "tf project")
set(CPACK_PACKAGE_DESCRIPTION_SUMMARY "Windows streaming line-oriented text file editor")
set(CPACK_PACKAGE_VERSION "${PROJECT_VERSION}")
set(CPACK_PACKAGE_FILE_NAME "tf-${PROJECT_VERSION}-windows-x64")
set(CPACK_PACKAGE_INSTALL_DIRECTORY "tf")
set(CPACK_PACKAGE_LICENSE "MIT")
set(CPACK_GENERATOR "ZIP")
include(CPack)

if(TF_ENABLE_TESTING AND BUILD_TESTING)
  enable_testing()
  find_package(Python3 COMPONENTS Interpreter QUIET)

  # Executable smoke/integration tests can only run when the build host is Windows.
  if(NOT CMAKE_CROSSCOMPILING)
    add_test(NAME smoke.version COMMAND $<TARGET_FILE:tf> --version)
    set_tests_properties(smoke.version PROPERTIES
      PASS_REGULAR_EXPRESSION "tf ${PROJECT_VERSION}"
      LABELS "quick;smoke"
      TIMEOUT 10
    )

    add_test(NAME smoke.help COMMAND $<TARGET_FILE:tf> --help)
    set_tests_properties(smoke.help PROPERTIES
      PASS_REGULAR_EXPRESSION "COMMANDS"
      LABELS "quick;smoke"
      TIMEOUT 10
    )
  else()
    message(STATUS "Cross-compiling for Windows: executable tests are not registered on the build host")
  endif()

  # PowerShell tests are native-Windows-only. Cross-compilation still builds the PE executable,
  # while runtime tests are executed by the Windows CI job.
  if(WIN32 AND CMAKE_HOST_WIN32 AND NOT CMAKE_CROSSCOMPILING)
    find_program(TF_POWERSHELL_EXE NAMES pwsh powershell powershell.exe pwsh.exe)

    if(TF_POWERSHELL_EXE)
      function(tf_add_powershell_test test_name script_name labels)
        add_test(NAME "${test_name}"
          COMMAND "${CMAKE_COMMAND}" -E env "TF_EXE=$<TARGET_FILE:tf>"
                  "${TF_POWERSHELL_EXE}" -NoLogo -NoProfile -NonInteractive
                  -ExecutionPolicy Bypass -File
                  "${CMAKE_CURRENT_SOURCE_DIR}/tests/${script_name}" ${ARGN}
        )
        set_tests_properties("${test_name}" PROPERTIES
          WORKING_DIRECTORY "${CMAKE_CURRENT_SOURCE_DIR}"
          LABELS "${labels}"
          RUN_SERIAL TRUE
          TIMEOUT 900
        )
      endfunction()

      tf_add_powershell_test(regression.byte_exact "run_tests.ps1" "quick;regression")
      tf_add_powershell_test(regression.m1_safety "m1_regression.ps1" "quick;regression;m1")
      tf_add_powershell_test(regression.m2_boundaries "m2_regression.ps1" "quick;regression;m2")
      tf_add_powershell_test(regression.documentation "docs_tests.ps1" "quick;docs")
      tf_add_powershell_test(regression.deep_quick "deep_tests.ps1" "quick;deep" -Gigabytes 0.15)

      add_test(NAME regression.deep_full
        COMMAND "${CMAKE_COMMAND}" -E env "TF_EXE=$<TARGET_FILE:tf>"
                "${TF_POWERSHELL_EXE}" -NoLogo -NoProfile -NonInteractive
                -ExecutionPolicy Bypass -File
                "${CMAKE_CURRENT_SOURCE_DIR}/tests/deep_tests.ps1" -Gigabytes 1.0
      )
      set_tests_properties(regression.deep_full PROPERTIES
        WORKING_DIRECTORY "${CMAKE_CURRENT_SOURCE_DIR}"
        LABELS "full;deep"
        RUN_SERIAL TRUE
        TIMEOUT 1800
      )
    else()
      message(WARNING "PowerShell was not found; Windows PowerShell regression tests are not registered")
    endif()

    if(Python3_Interpreter_FOUND)
      add_test(NAME regression.fuzz_quick_seed1
        COMMAND "${CMAKE_COMMAND}" -E env "TF_EXE=$<TARGET_FILE:tf>"
                "${Python3_EXECUTABLE}" "${CMAKE_CURRENT_SOURCE_DIR}/tests/fuzz.py" 400 1)
      add_test(NAME regression.fuzz_quick_seed2
        COMMAND "${CMAKE_COMMAND}" -E env "TF_EXE=$<TARGET_FILE:tf>"
                "${Python3_EXECUTABLE}" "${CMAKE_CURRENT_SOURCE_DIR}/tests/fuzz.py" 400 2)
      add_test(NAME regression.fuzz_full_seed1
        COMMAND "${CMAKE_COMMAND}" -E env "TF_EXE=$<TARGET_FILE:tf>"
                "${Python3_EXECUTABLE}" "${CMAKE_CURRENT_SOURCE_DIR}/tests/fuzz.py" 2000 1)
      add_test(NAME regression.fuzz_full_seed2
        COMMAND "${CMAKE_COMMAND}" -E env "TF_EXE=$<TARGET_FILE:tf>"
                "${Python3_EXECUTABLE}" "${CMAKE_CURRENT_SOURCE_DIR}/tests/fuzz.py" 2000 2)
      set_tests_properties(
        regression.fuzz_quick_seed1 regression.fuzz_quick_seed2
        PROPERTIES
          WORKING_DIRECTORY "${CMAKE_CURRENT_SOURCE_DIR}"
          LABELS "quick;fuzz"
          RUN_SERIAL TRUE
          TIMEOUT 1800
      )
      set_tests_properties(
        regression.fuzz_full_seed1 regression.fuzz_full_seed2
        PROPERTIES
          WORKING_DIRECTORY "${CMAKE_CURRENT_SOURCE_DIR}"
          LABELS "full;fuzz"
          RUN_SERIAL TRUE
          TIMEOUT 3600
      )
    else()
      message(WARNING "Python 3 was not found; differential fuzz tests are not registered")
    endif()
  elseif(WIN32)
    message(STATUS "Windows runtime tests are skipped during cross-compilation")
  endif()

  if(Python3_Interpreter_FOUND)
    add_test(NAME release.metadata
      COMMAND "${Python3_EXECUTABLE}" "${CMAKE_CURRENT_SOURCE_DIR}/tests/release_metadata.py"
              "${CMAKE_CURRENT_SOURCE_DIR}" "${PROJECT_VERSION}")
    set_tests_properties(release.metadata PROPERTIES
      WORKING_DIRECTORY "${CMAKE_CURRENT_SOURCE_DIR}"
      LABELS "quick;release"
      TIMEOUT 10
    )
  else()
    message(WARNING "Python 3 was not found; release metadata test is not registered")
  endif()
endif()
