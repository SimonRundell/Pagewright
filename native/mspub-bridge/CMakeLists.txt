cmake_minimum_required(VERSION 3.20)
project(mspubbridge LANGUAGES CXX)

set(CMAKE_CXX_STANDARD 17)
set(CMAKE_CXX_STANDARD_REQUIRED ON)

find_package(PkgConfig REQUIRED)
pkg_check_modules(LIBMSPUB REQUIRED IMPORTED_TARGET libmspub-0.1)
pkg_check_modules(LIBREVENGE REQUIRED IMPORTED_TARGET librevenge-0.0)
pkg_check_modules(LIBREVENGE_STREAM REQUIRED IMPORTED_TARGET librevenge-stream-0.0)
find_package(nlohmann_json CONFIG REQUIRED)

add_library(mspubbridge SHARED
    src/bridge.cpp
    src/JsonRecordingDrawingInterface.cpp
)

target_link_libraries(mspubbridge PRIVATE
    PkgConfig::LIBMSPUB
    PkgConfig::LIBREVENGE
    PkgConfig::LIBREVENGE_STREAM
    nlohmann_json::nlohmann_json
)

# Export every symbol by default so the DLL doesn't need __declspec(dllexport) sprinkled
# through MinGW-built code; the public C ABI itself is still marked explicitly in bridge.h.
set(CMAKE_WINDOWS_EXPORT_ALL_SYMBOLS OFF)

set_target_properties(mspubbridge PROPERTIES
    OUTPUT_NAME "mspubbridge"
    PREFIX ""
    RUNTIME_OUTPUT_DIRECTORY "${CMAKE_BINARY_DIR}/bin"
)

# mspubbridge.dll is MinGW-built (see native/README.md for why) and dynamically links libmspub,
# librevenge and their own dependencies (ICU, zlib, libstdc++, etc). None of that is on a plain
# Windows machine's PATH, so every runtime DLL the linker actually used gets copied next to
# mspubbridge.dll. ldd (from the same MSYS2 ucrt64 shell used to build) lists the full closure.
find_program(LDD_EXECUTABLE ldd)
if(LDD_EXECUTABLE)
    add_custom_command(TARGET mspubbridge POST_BUILD
        COMMAND ${CMAKE_COMMAND}
            -DLDD_EXECUTABLE=${LDD_EXECUTABLE}
            -DTARGET_DLL=$<TARGET_FILE:mspubbridge>
            -DOUTPUT_DIR=$<TARGET_FILE_DIR:mspubbridge>
            -P ${CMAKE_CURRENT_SOURCE_DIR}/cmake/CopyRuntimeDeps.cmake
        COMMENT "Copying mspubbridge.dll's MinGW/libmspub runtime DLLs"
    )
endif()
