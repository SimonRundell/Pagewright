# Pagewright: Progress Log

Tracks work against DESIGN.md. Newest entries first. Each entry says what changed, why, and what it means for the next step.

## 2026-12-14 — Solution scaffold, Core document model, Phase 0 spike 3 (WPF + Skia canvas, PDF, print)

### What's in place

**Repo**
- Git repository initialised at the project root. `.gitignore` excludes `bin/`, `obj/`, `TestDocuments/` (the corpus folder — see "Deviation" below), native build output, and `*.config.json`.
- `Pagewright.slnx` — the new XML solution format (the installed SDK's `dotnet new sln` produces `.slnx`, not `.sln`; functionally equivalent, open with `dotnet build Pagewright.slnx` or Visual Studio 2022 17.13+/VS "18").
- Full project layout per DESIGN.md section 4: `native/mspub-bridge/` (empty, see below), `src/Pagewright.Core`, `src/Pagewright.Layout`, `src/Pagewright.Render`, `src/Pagewright.Import.Pub`, `src/Pagewright.App`, `tools/CorpusRunner` (scaffolded, no logic yet), `tests/Pagewright.Tests`.
- All projects target `net8.0` (`net8.0-windows` for the WPF app), matching DESIGN.md section 3. `.NET 8/9/10 SDKs and the net8.0 WindowsDesktop runtime are installed on this machine.

**Pagewright.Core — document model (DESIGN.md section 5)**
- `Model/`: `Publication`, `Page`, `MasterPage`, `Frame` (abstract, with `TextFrame`, `PictureFrame`, `ShapeFrame`, `LineFrame`, `TableFrame` stub), `Story`/`Paragraph`/`Run`, `ParagraphStyle`/`CharacterStyle`/`StyleSheet`, `ColorScheme`, `FontScheme`, `MediaItem`, `ImportReport`/`ImportWarning`, `PathData` (a Skia-free vector path so Core has no rendering-library dependency), `DocColor`/`DocRectangle`.
- `Commands/`: `ICommand`, `CommandManager` (undo/redo stacks), and three starter commands (`SetFrameBoundsCommand`, `AddFrameCommand`, `DeleteFrameCommand`) proving the pattern. The editor (phase 2) will add more as features need them — not building these speculatively ahead of the UI that uses them.
- `Serialization/PgwDocument.cs`: saves/loads `.pgw` as a zip with `document.json` (System.Text.Json, polymorphic `Frame` via `JsonPolymorphic`/`JsonDerivedType`) plus a `media/` folder holding each `MediaItem`'s raw bytes under its own file (kept out of the JSON so the document stays diffable, per section 4).
  - **Gotcha resolved:** System.Text.Json does not populate get-only collection properties (`List<Page> Pages { get; }` etc.) on deserialize by default — it silently leaves them empty. Fixed with `JsonSerializerOptions.PreferredObjectCreationHandling = JsonObjectCreationHandling.Populate`. Caught by a round-trip test; worth remembering if new get-only collections are added to the model later.
- XML doc comments on public members throughout, per section 3's "docs in code" decision.

**Pagewright.Render — screen/PDF/print renderer (DESIGN.md section 7)**
- `PageRenderer`: draws a `Page` (master background + frames in z-order) onto any `SKCanvas`. Handles shapes (rect/rounded-rect/ellipse/custom path), lines, fill/stroke/dash/simple shadow, picture frames (decodes and draws embedded media, or a placeholder cross if the frame has none), and a **placeholder** text renderer (plain, unshaped `SKFont` text — real layout is Pagewright.Layout's job and hasn't been built yet; see "Not yet done").
- `PdfExporter`: one page per publication page via `SKDocument.CreatePdf`, same `PageRenderer`.
- `BitmapRenderer`: rasterises a page to an `SKBitmap` at an arbitrary DPI, for printing.
- All three share the one `PageRenderer`, as section 7 requires ("one drawing path... so output matches").

**Pagewright.App — spike host**
- `MainWindow`: a `SkiaSharp.Views.WPF.SKElement` canvas showing a generated 200-shape test page (`SamplePublicationFactory`), an fps counter driven off `CompositionTarget.Rendering`, and working **Export PDF** and **Print** buttons (print renders via `BitmapRenderer` at the printer's reported DPI, then goes through `System.Windows.Controls.PrintDialog.PrintVisual`).
- **Verified live, not just compiled:** built and ran the app, confirmed via an actual screenshot (Windows has no desktop-automation tool available in this session, so I used `System.Drawing`/`Graphics.CopyFromScreen` from PowerShell to capture the running window) — 200 rotated, coloured, anti-aliased shapes rendered correctly, steady **~100 fps**, well above the phase-0 target of 60 fps at 200 objects. Export PDF button click was attempted via simulated mouse input but didn't land reliably on a background window (Windows ignores the first click on an inactive window in some cases) — not pursued further since the export path itself is already covered by an automated test (below). Killed the spike process afterwards.

**Tests (`tests/Pagewright.Tests`, xunit)** — 5 passing:
- Document model + `.pgw` round-trip (pages, frames, a story's text, embedded media bytes).
- Undo/redo via `CommandManager` (bounds change, and redo-stack-clears-on-new-execute).
- `PageRenderer` draws 200 shape frames and visibly changes pixels (not just "doesn't throw").
- `PdfExporter` produces a non-empty, real PDF file.

This satisfies DESIGN.md section 11's smoke-test list for everything that doesn't need the native importer: "app launches, a page renders, PDF export produces a non-empty file, print preview opens [— print *dialog* opens; see note], save and reload round-trips a small .pgw." ✅ except the .pub-open item, which needs the native bridge (not started — see below).

### Decisions and deviations from DESIGN.md (flagging per the document's own instruction to report, not hide, these)

1. **Solution file is `.slnx`, not `.sln`.** The installed SDK (10.0.302) defaults `dotnet new sln` to the new XML format. No functional difference; mentioned only so nobody goes looking for a missing `.sln`.
2. **Corpus folder is `TestDocuments/`, not `corpus/`.** You'd already created `TestDocuments/` for `.pub`+`.pdf` pairs before I started, so I pointed `.gitignore` at that name instead of introducing a second, empty `corpus/` folder. Functionally identical to section 4's `corpus/`. If you'd rather I used `corpus/` to match the doc literally, easy to add as an alias.
3. **`PathData` lives in Core without SkiaSharp.** Section 5 describes `ShapeFrame` as holding "preset shape or `SKPath` data." Core has no reference to SkiaSharp (by design — SkiaSharp is scoped to Layout/Render in the tech table), so `ShapeFrame.CustomPath` is a small library-agnostic `PathData`/`PathSegment` type that `PageRenderer` converts to an actual `SKPath`. Keeps Core's only dependency `System.Text.Json`.
4. **Native bridge not started yet — and the vcpkg plan needs revising before it is.** Researched this before touching it (section 6.1 says to check vcpkg first): **vcpkg has no port for libmspub or librevenge.** Upstream libmspub builds with autotools, not CMake, and needs Boost, ICU, zlib and librevenge first — a real build-from-source on Windows is a multi-day side-quest on its own. The pragmatic path: MSYS2 ships **prebuilt** `mingw-w64-*-libmspub` packages (built January 2025) via `pacman`, pulling in librevenge/Boost/ICU/zlib already built. The bridge DLL would then be built with MinGW-w64 GCC (via MSYS2's own CMake/Ninja) rather than MSVC — this is fine for a P/Invoke'd native DLL as long as its MinGW runtime DLLs (`libstdc++-6.dll`, `libgcc_s_seh-1.dll`, `libwinpthread-1.dll`) ship alongside `mspubbridge.dll`. **MSYS2 is not installed on this machine yet.** Installing it (and the needed pacman packages) is the next concrete step for the native bridge, and I wanted to flag it before doing it since it's a new system-level toolchain, not something scoped to the repo folder.

### Not yet done (explicitly, so nothing is assumed finished)

- **Native bridge (section 6.1) and managed mapper (6.2)** — not started. This is Phase 0 spike 1, and per section 9 it's one of the two "go/no-go" spikes. Blocked on: (a) your decision on the MSYS2 approach above, and (b) at least a few real `.pub` files in `TestDocuments/` to test against — **the folder is currently empty.**
- **Text layout spike (section 9, spike 2)** — not started. `Pagewright.Layout` has the `HarfBuzzSharp`/`SkiaSharp` package references but no code yet. This is the other go/no-go spike and DESIGN.md calls it the riskiest part of the whole project — recommend tackling it next, in parallel with or just after the native bridge, rather than last.
- `CorpusRunner` — project exists, no logic. Needs the importer (above) before it's useful.
- Editor features (phase 2), templates/booklet printing (phase 3), polish (phase 4) — not started; correctly out of scope until the phase-0 gate is passed.
- `THIRD-PARTY-NOTICES.md` — not written yet. Should list SkiaSharp, HarfBuzzSharp (both MIT) now, and libmspub/librevenge (MPL 2.0 / LGPL 2.1+) once the native bridge lands.

### Inputs still needed from you (DESIGN.md section 12)

- `.pub` + reference-PDF pairs in `TestDocuments/` — needed to do anything real with the native bridge or CorpusRunner. Currently empty.
- A fonts list (which fonts the real files use, which are installed on target machines) — feeds section 8's font-substitution table.
- A ranked list of which Publisher features you actually use day to day — this reorders phases 2/3's feature list.

### Known rough edges (not blocking, worth a pass later)

- `SkiaSharp.Views.WPF` 4.159.0 only ships a .NET Framework target; it loads into net8.0-windows fine via NuGet's compatibility fallback (`NU1701` warning) — this is a common, working pattern, but worth re-checking if a future SkiaSharp release adds a proper net8 target.
- `PageRenderer`'s `SKPath` mutator calls (`AddRect`, `AddOval`, `MoveTo`, etc.) are flagged obsolete in this SkiaSharp version in favour of `SKPathBuilder`. Still functionally correct; a cleanup pass could migrate them.
- `MainWindow`'s simulated-click test for the Export PDF button didn't reliably trigger (see above) — not a product bug, just a limitation of testing a background window without a real desktop-automation tool in this session.
