cmake_minimum_required(VERSION 3.21)
project(YuvaCore LANGUAGES CXX)

if(NOT WIN32 OR NOT MSVC OR NOT CMAKE_SIZEOF_VOID_P EQUAL 8)
    message(FATAL_ERROR "Yuva requires the x64 Microsoft C++ toolchain and Windows SDK.")
endif()

add_library(Yuva.Core SHARED src/pairing.cpp src/screenshot.cpp src/files.cpp src/history.cpp)
target_link_libraries(Yuva.Core PRIVATE bcrypt gdiplus ole32 shell32 user32 gdi32 wtsapi32 winsqlite3)

add_executable(Yuva.Watchdog WIN32 src/watchdog.cpp)
target_link_libraries(Yuva.Watchdog PRIVATE ole32 shell32)

add_executable(Yuva.Filter WIN32 src/filter.cpp)
target_link_libraries(Yuva.Filter PRIVATE fwpuclnt ws2_32 shell32 ole32)

foreach(target Yuva.Core Yuva.Watchdog Yuva.Filter)
    target_compile_features(${target} PRIVATE cxx_std_20)
    target_compile_definitions(${target} PRIVATE UNICODE _UNICODE WIN32_LEAN_AND_MEAN NOMINMAX _WIN32_WINNT=0x0A00)
    target_compile_options(${target} PRIVATE /W4 /permissive- /utf-8)
    set_property(TARGET ${target} PROPERTY MSVC_RUNTIME_LIBRARY "MultiThreaded$<$<CONFIG:Debug>:Debug>")
endforeach()
