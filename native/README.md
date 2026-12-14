# native/mspub-bridge

A small C++ DLL wrapping libmspub + librevenge behind the C ABI DESIGN.md section 6.1 specifies:

```c
int  mspub_import(const uint8_t* data, size_t length, char** jsonOut, char** errorOut);
void mspub_free(char* p);
```

It runs `libmspub::MSPUBDocument::parse` with a custom `librevenge::RVNGDrawingInterface`
(`JsonRecordingDrawingInterface`) that records every call libmspub makes — `startPage`,
`setStyle`, `drawRectangle`, `insertText`, `drawGraphicObject`, and so on — into a JSON document:
`{"calls": [{"op": "...", "props": {...}}, ...]}`. Property lists are converted generically
(walking `RVNGPropertyList::Iter`, recursing into nested property-list-vectors), so there's no
per-call-type special casing except `insertText`, which carries a plain string instead of a
property list. Binary data (embedded images) comes out already base64-encoded, because
`RVNGProperty::getStr()` on a binary-data property returns that — matching section 6.1's
"embedded images are emitted as base64 plus MIME type" without any extra code here.

Mapping this JSON into a `Publication` (DESIGN.md section 6.2) is **not** done here — that's
`Pagewright.Import.Pub`'s `PubImporter`, a managed-code concern, and hasn't been written yet.

## Build toolchain — a deviation from the design doc, and why

DESIGN.md section 6.1 says: "Check whether vcpkg already carries libmspub and librevenge. If
not, build both from source with CMake." I checked — **vcpkg has no port for either.** Upstream
libmspub builds with autotools, not CMake, and needs Boost, ICU, zlib and librevenge built first;
doing that from source on Windows is a multi-day undertaking on its own, disproportionate to a
phase-0 spike.

**What this project actually does instead:** MSYS2 ships prebuilt `libmspub` and `librevenge`
packages for its `ucrt64` environment (GCC + the Universal CRT — the same C runtime .NET itself
uses on Windows, not the legacy `msvcrt.dll`). `mspub-bridge` is built with that GCC, via CMake +
Ninja, linking against those prebuilt libraries. The result, `mspubbridge.dll`, exports a plain
`extern "C"` ABI, so it P/Invokes from C# exactly like an MSVC-built DLL would — the compiler that
built it is invisible from the C# side. The only cost is that `mspubbridge.dll` brings MinGW
runtime DLLs with it (`libstdc++-6.dll`, `libgcc_s_seh-1.dll`, `libwinpthread-1.dll`) alongside
`libmspub-0.1.dll`, `librevenge-0.0.dll`, `librevenge-stream-0.0.dll`, and ICU (`libicu{uc,in,dt}78.dll`
— `libicudt78.dll`, ICU's data file, is ~33 MB and is the bulk of that list). All of them get
copied next to `mspubbridge.dll` automatically by the build (see below) — they are not currently
part of any installer, since there isn't one yet.

Note also that libmspub is **not** in the legacy `mingw64` MSYS2 repo (the GCC+`msvcrt.dll`
environment) — only in `ucrt64`, `clang64` and `clangarm64`. If a future MSYS2 update drops it
from `ucrt64`, the fallback is `clang64` (Clang + UCRT), which carries it too.

## Prerequisites

1. **MSYS2**, installed to `C:\msys64` (the default). If it's not already on the machine:
   ```powershell
   # Download from https://github.com/msys2/msys2-installer/releases, then:
   msys2-x86_64-<date>.exe install --root C:/msys64 --confirm-command --accept-messages
   ```
2. **Packages**, from an MSYS2 shell (`C:\msys64\usr\bin\bash.exe`, or `msys2.exe`):
   ```bash
   pacman -Syu   # first run updates core packages; re-run once if it asks you to restart the shell
   pacman -S --needed \
     mingw-w64-ucrt-x86_64-gcc \
     mingw-w64-ucrt-x86_64-cmake \
     mingw-w64-ucrt-x86_64-ninja \
     mingw-w64-ucrt-x86_64-libmspub \
     mingw-w64-ucrt-x86_64-nlohmann-json
   ```
   (`librevenge` comes in as libmspub's dependency.)

   If `pacman` reports `SSL certificate ... self-signed certificate in certificate chain` for some
   mirrors: that's a TLS-inspecting proxy (common on a managed/corporate network) breaking straight
   HTTPS to `mirror.msys2.org` for some but not all mirrors in the pool. `pacman` skips the bad ones
   and keeps going — this showed up during setup here and every package still installed
   successfully. If every mirror fails, that's a harder block (the proxy may need a CA cert added
   to MSYS2's trust store) — not something to work around silently.

## Building

```bash
# from an MSYS2 shell, with ucrt64's compilers on PATH:
export PATH=/ucrt64/bin:$PATH
cd native/mspub-bridge
cmake -S . -B build -G Ninja
cmake --build build
```

Output: `native/mspub-bridge/build/bin/mspubbridge.dll`, plus every runtime DLL it needs, copied
there automatically by a post-build step (`cmake/CopyRuntimeDeps.cmake`) that runs `ldd` on the
freshly built DLL and copies anything that isn't a stock Windows DLL. `build/` is git-ignored —
every machine that touches this project builds its own copy rather than committing ~40 MB of
native binaries.

`Pagewright.Import.Pub`'s `NativeBridge` finds this output directory at runtime by walking up
from the running .NET app's folder looking for `native/mspub-bridge/build/bin` — convenient for
development inside this repo, but **not a real deployment story**. Before this ships to anyone
else, that needs replacing with an actual packaging step that puts `mspubbridge.dll` and its
dependencies next to `Pagewright.App.exe` (or an installer that does the same). Not done yet.

## Verified so far

`tools/CorpusRunner` calls `mspub_import` on every `.pub` file in `TestDocuments/` and reports
call counts. Against the 7 real files supplied so far (newsletters/worksheets, mixed text and
embedded images): **7/7 parsed (`MSPUB_IMPORT_OK`)**. See `PROGRESS.md` for the full run and what
it does and doesn't prove.

## Licensing

Both libmspub and librevenge are dual MPL 2.0 / LGPL 2.1+ (confirmed from the license files MSYS2
bundles with each package, at `/ucrt64/share/licenses/{libmspub,librevenge}`). Per DESIGN.md
section 10: they stay in this separate native DLL, their notices are preserved (not modified —
the bridge only links against them, it doesn't patch their source), and this is compatible with
an MIT-licensed application loading the DLL. nlohmann/json is MIT. See `THIRD-PARTY-NOTICES.md`
at the repo root.
