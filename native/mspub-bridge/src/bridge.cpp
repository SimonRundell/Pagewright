#include "bridge.h"
#include "JsonRecordingDrawingInterface.h"

#include <librevenge-stream/librevenge-stream.h>
#include <libmspub/libmspub.h>

#include <cstdlib>
#include <cstring>
#include <new>

namespace
{

char *DuplicateString(const std::string &s)
{
    char *copy = static_cast<char *>(std::malloc(s.size() + 1));
    if (!copy)
    {
        return nullptr;
    }
    std::memcpy(copy, s.c_str(), s.size() + 1);
    return copy;
}

void SetError(char **errorOut, const char *message)
{
    if (errorOut)
    {
        *errorOut = DuplicateString(message);
    }
}

} // namespace

extern "C" MSPUBBRIDGE_API int mspub_import(const uint8_t *data, size_t length, char **jsonOut, char **errorOut)
{
    if (jsonOut)
    {
        *jsonOut = nullptr;
    }
    if (errorOut)
    {
        *errorOut = nullptr;
    }

    if (!data || length == 0 || !jsonOut)
    {
        SetError(errorOut, "mspub_import: null data or zero length");
        return MSPUB_IMPORT_INVALID_ARGS;
    }

    try
    {
        librevenge::RVNGStringStream input(data, static_cast<unsigned int>(length));

        if (!libmspub::MSPUBDocument::isSupported(&input))
        {
            SetError(errorOut, "libmspub reports this file is not a supported Publisher format or version");
            return MSPUB_IMPORT_UNSUPPORTED_FORMAT;
        }

        JsonRecordingDrawingInterface painter;
        const bool parsed = libmspub::MSPUBDocument::parse(&input, &painter);

        if (!parsed)
        {
            SetError(errorOut, "libmspub::MSPUBDocument::parse returned false");
            return MSPUB_IMPORT_PARSE_FAILED;
        }

        nlohmann::json document = nlohmann::json::object();
        document["calls"] = painter.Calls();

        *jsonOut = DuplicateString(document.dump());
        if (!*jsonOut)
        {
            SetError(errorOut, "out of memory allocating result JSON");
            return MSPUB_IMPORT_EXCEPTION;
        }

        return MSPUB_IMPORT_OK;
    }
    catch (const std::exception &ex)
    {
        SetError(errorOut, ex.what());
        return MSPUB_IMPORT_EXCEPTION;
    }
    catch (...)
    {
        SetError(errorOut, "unknown exception in mspub_import");
        return MSPUB_IMPORT_EXCEPTION;
    }
}

extern "C" MSPUBBRIDGE_API void mspub_free(char *p)
{
    std::free(p);
}
