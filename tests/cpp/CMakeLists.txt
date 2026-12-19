# Tests of the C++ engine, built by its CMake project (src/MagneticBorders/cpp), which adds this folder when
# MB_BUILD_TESTS is ON. One executable per test group, and the ctest label of the group (docs/how-it-works/tests.md):
#   mb_unit_tests         unit         pure logic of core/ and app/, no Windows headers
#   mb_integration_tests  integration  the Win32 adapters and the host against real Windows
#   mb_conformance_tests  conformance  the fixture parser, runner, and checker; plus `fixtures` over tests/fixtures
set(INSTALL_GTEST OFF CACHE BOOL "" FORCE)
set(gtest_force_shared_crt ON CACHE BOOL "" FORCE)
FetchContent_Declare(googletest
  URL https://github.com/google/googletest/archive/refs/tags/v1.15.2.zip
  URL_HASH SHA256=f179ec217f9b3b3f3c6e8b02d3e7eda997b49e4ce26d6b235c9053bec9c0bf9f
  DOWNLOAD_EXTRACT_TIMESTAMP TRUE
  SYSTEM)
FetchContent_MakeAvailable(googletest)
include(GoogleTest)

set(MB_FIXTURES_DIR ${CMAKE_CURRENT_SOURCE_DIR}/../fixtures)

add_executable(mb_unit_tests
  unit/core_tests.cpp unit/attraction_tests.cpp unit/pointer_drag_tests.cpp unit/controller_tests.cpp
  unit/settings_tests.cpp unit/elevated_notice_tests.cpp unit/move_diagnostics_tests.cpp unit/slow_windows_tests.cpp unit/ui_requests_tests.cpp)
target_link_libraries(mb_unit_tests PRIVATE mb_app GTest::gtest_main)
mb_warnings(mb_unit_tests)
mb_link_flags(mb_unit_tests)
gtest_discover_tests(mb_unit_tests DISCOVERY_MODE PRE_TEST PROPERTIES LABELS unit)

add_executable(mb_conformance_tests conformance/fixture_tests.cpp)
target_link_libraries(mb_conformance_tests PRIVATE mb_fixture GTest::gtest_main)
target_compile_definitions(mb_conformance_tests PRIVATE MB_FIXTURES_DIR="${MB_FIXTURES_DIR}")
mb_warnings(mb_conformance_tests)
mb_link_flags(mb_conformance_tests)
gtest_discover_tests(mb_conformance_tests DISCOVERY_MODE PRE_TEST PROPERTIES LABELS conformance)
add_test(NAME fixtures COMMAND fixture_runner ${MB_FIXTURES_DIR})
set_tests_properties(fixtures PROPERTIES LABELS conformance)

if(WIN32)
  add_executable(mb_integration_tests integration/win32_tests.cpp ${PROJECT_SOURCE_DIR}/host/settings.cpp)
  target_link_libraries(mb_integration_tests PRIVATE mb_win32 GTest::gtest_main)
  mb_warnings(mb_integration_tests)
  mb_link_flags(mb_integration_tests)
  gtest_discover_tests(mb_integration_tests DISCOVERY_MODE PRE_TEST PROPERTIES LABELS integration)
endif()
