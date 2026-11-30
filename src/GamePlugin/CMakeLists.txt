cmake_minimum_required(VERSION 3.20)
project(hauldeck_plugin LANGUAGES CXX)

# Folder that contains scssdk.h from the official SCS SDK.
# The GitHub build downloads the SDK and passes this in automatically.
set(SCS_SDK_INCLUDE "" CACHE PATH "Path to the SCS SDK 'include' folder (the one with scssdk.h)")
if(NOT EXISTS "${SCS_SDK_INCLUDE}/scssdk.h")
  message(FATAL_ERROR "SCS_SDK_INCLUDE must point at the SCS SDK include folder (scssdk.h not found in '${SCS_SDK_INCLUDE}')")
endif()

set(CMAKE_CXX_STANDARD 17)
set(CMAKE_CXX_STANDARD_REQUIRED ON)

add_library(hauldeck SHARED hauldeck_plugin.cpp hauldeck_plugin.def)
target_include_directories(hauldeck PRIVATE "${SCS_SDK_INCLUDE}")
target_link_libraries(hauldeck PRIVATE Ws2_32)

if(MSVC)
  # Static runtime so the DLL has no extra dependencies on players' PCs.
  set_property(TARGET hauldeck PROPERTY MSVC_RUNTIME_LIBRARY "MultiThreaded$<$<CONFIG:Debug>:Debug>")
  target_compile_options(hauldeck PRIVATE /W4 /permissive-)
endif()
