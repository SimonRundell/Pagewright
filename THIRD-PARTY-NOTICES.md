# Third-party notices

Pagewright is private-use-only for now (DESIGN.md section 1); this file is kept up to date from
the start anyway so it's accurate the day the project does go open source (MIT, per section 10).

| Component | License | Used by | Notes |
|---|---|---|---|
| [SkiaSharp](https://github.com/mono/SkiaSharp) | MIT | Pagewright.Render, Pagewright.Layout, Pagewright.App | Canvas rendering, PDF export |
| [HarfBuzzSharp](https://github.com/mono/SkiaSharp) | MIT | Pagewright.Layout | Text shaping (not yet used — package referenced, spike not started) |
| [libmspub](https://github.com/LibreOffice/libmspub) | MPL 2.0 / LGPL 2.1+ | native/mspub-bridge | Reverse-engineered Publisher file parser (Document Liberation Project). Linked, not modified; kept in its own DLL per DESIGN.md section 10 |
| [librevenge](https://github.com/LibreOffice/librevenge) | MPL 2.0 / LGPL 2.1+ | native/mspub-bridge | Drawing-interface abstraction libmspub emits through |
| [nlohmann/json](https://github.com/nlohmann/json) | MIT | native/mspub-bridge | JSON serialisation of the recorded librevenge call stream |

Licence texts: see each project's repository, or (for libmspub/librevenge specifically) the copies
MSYS2 bundles at `C:\msys64\ucrt64\share\licenses\{libmspub,librevenge}` on a machine that has
built the native bridge.

Not used, and intentionally not: no code was copied from Scribus or LibreOffice (GPL/MPL mix)
into any managed (C#) source file, per DESIGN.md section 10.
