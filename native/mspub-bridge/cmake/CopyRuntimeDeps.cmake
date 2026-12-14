# Invoked as a POST_BUILD step (see CMakeLists.txt). Runs `ldd` on the freshly built DLL, takes
# every dependency that resolved to a path outside C:/Windows (i.e. not an OS DLL — ucrtbase,
# kernel32 and friends are already on every target machine), and copies those next to it.
execute_process(
    COMMAND ${LDD_EXECUTABLE} ${TARGET_DLL}
    OUTPUT_VARIABLE LDD_OUTPUT
)

string(REPLACE "\n" ";" LDD_LINES "${LDD_OUTPUT}")

foreach(LINE ${LDD_LINES})
    # Lines look like: "	librevenge-0.0.dll => /ucrt64/bin/librevenge-0.0.dll (0x...)"
    if(LINE MATCHES "=> (/[^ ]+\\.dll)")
        set(DEP_PATH "${CMAKE_MATCH_1}")
        string(TOLOWER "${DEP_PATH}" DEP_PATH_LOWER)
        if(NOT DEP_PATH_LOWER MATCHES "^/c/windows/")
            # ldd (an MSYS program) prints POSIX-style paths like /ucrt64/bin/foo.dll; translate
            # back to a real Windows path CMake's file(COPY) can open.
            string(REPLACE "/" "\\" WIN_SUFFIX "${DEP_PATH}")
            set(WIN_PATH "C:\\msys64${WIN_SUFFIX}")
            file(COPY "${WIN_PATH}" DESTINATION "${OUTPUT_DIR}")
        endif()
    endif()
endforeach()
