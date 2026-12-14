using System.Reflection;
using System.Runtime.InteropServices;

namespace Pagewright.Import.Pub;

/// <summary>Raw P/Invoke surface for mspubbridge.dll's C ABI (DESIGN.md section 6.1). Not for direct use — see <see cref="MspubBridge"/>.</summary>
internal static partial class NativeBridge
{
    private const string LibraryName = "mspubbridge";

    static NativeBridge()
    {
        NativeLibrary.SetDllImportResolver(typeof(NativeBridge).Assembly, ResolveLibrary);
    }

    [LibraryImport(LibraryName)]
    internal static partial int mspub_import(byte[] data, nuint length, out nint jsonOut, out nint errorOut);

    [LibraryImport(LibraryName)]
    internal static partial void mspub_free(nint p);

    /// <summary>
    /// There's no installer yet to put mspubbridge.dll and its MinGW/libmspub runtime DLLs next to
    /// every consuming app's output, so until that exists we find the CMake build's own output
    /// directory by walking up from the running app toward the repo root. See native/README.md.
    /// </summary>
    private static nint ResolveLibrary(string libraryName, Assembly assembly, DllImportSearchPath? searchPath)
    {
        if (libraryName != LibraryName)
        {
            return 0;
        }

        var directory = FindNativeBridgeDirectory();
        if (directory is null)
        {
            return 0;
        }

        var dllPath = Path.Combine(directory, "mspubbridge.dll");
        return File.Exists(dllPath) ? NativeLibrary.Load(dllPath) : 0;
    }

    private static string? FindNativeBridgeDirectory()
    {
        var overrideDir = Environment.GetEnvironmentVariable("PAGEWRIGHT_NATIVE_BRIDGE_DIR");
        if (overrideDir is not null && Directory.Exists(overrideDir))
        {
            return overrideDir;
        }

        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, "native", "mspub-bridge", "build", "bin");
            if (Directory.Exists(candidate))
            {
                return candidate;
            }
        }

        return null;
    }
}

/// <summary>Status codes mirroring <c>MspubImportStatus</c> in native/mspub-bridge/src/bridge.h.</summary>
public enum MspubImportStatus
{
    Ok = 0,
    UnsupportedFormat = 1,
    ParseFailed = 2,
    InvalidArgs = 3,
    Exception = 4,
}

/// <summary>The result of one call into the native bridge: either a JSON command stream, or a status and message explaining why not.</summary>
public sealed record MspubImportResult(MspubImportStatus Status, string? Json, string? Error)
{
    public bool Succeeded => Status == MspubImportStatus.Ok;
}

/// <summary>
/// Thin, safe wrapper over the native bridge: marshals bytes in, owns the native-allocated strings
/// just long enough to copy them into managed memory, then frees them. See native/README.md for how
/// mspubbridge.dll and its MinGW/libmspub runtime DLLs get next to the app.
/// </summary>
public static class MspubBridge
{
    public static MspubImportResult Import(byte[] data)
    {
        ArgumentNullException.ThrowIfNull(data);

        var status = (MspubImportStatus)NativeBridge.mspub_import(data, (nuint)data.Length, out var jsonPtr, out var errorPtr);

        try
        {
            var json = jsonPtr != 0 ? Marshal.PtrToStringUTF8(jsonPtr) : null;
            var error = errorPtr != 0 ? Marshal.PtrToStringUTF8(errorPtr) : null;
            return new MspubImportResult(status, json, error);
        }
        finally
        {
            if (jsonPtr != 0)
            {
                NativeBridge.mspub_free(jsonPtr);
            }

            if (errorPtr != 0)
            {
                NativeBridge.mspub_free(errorPtr);
            }
        }
    }
}
