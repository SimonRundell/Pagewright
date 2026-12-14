// Public C ABI for mspubbridge.dll, consumed from C# via P/Invoke (DESIGN.md section 6.1).
// Kept deliberately tiny: everything else about the parse lives in the JSON it returns.
#pragma once

#include <stddef.h>
#include <stdint.h>

#if defined(_WIN32)
#define MSPUBBRIDGE_API __declspec(dllexport)
#else
#define MSPUBBRIDGE_API
#endif

extern "C"
{

    enum MspubImportStatus
    {
        MSPUB_IMPORT_OK = 0,
        MSPUB_IMPORT_UNSUPPORTED_FORMAT = 1,
        MSPUB_IMPORT_PARSE_FAILED = 2,
        MSPUB_IMPORT_INVALID_ARGS = 3,
        MSPUB_IMPORT_EXCEPTION = 4,
    };

    /// Parses a .pub file already read into memory. On MSPUB_IMPORT_OK, *jsonOut is a
    /// malloc'd, NUL-terminated UTF-8 JSON document (free with mspub_free) describing every
    /// librevenge::RVNGDrawingInterface call libmspub made while parsing. On any other status,
    /// *errorOut is set instead (also malloc'd; also freed with mspub_free) and *jsonOut is null.
    MSPUBBRIDGE_API int mspub_import(const uint8_t *data, size_t length, char **jsonOut, char **errorOut);

    /// Frees a string previously returned through jsonOut or errorOut.
    MSPUBBRIDGE_API void mspub_free(char *p);

}
