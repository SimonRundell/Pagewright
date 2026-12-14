# Pagewright: Progress Log

Tracks work against DESIGN.md. Newest entries first. Each entry says what changed, why, and what it means for the next step.

## 2026-12-14 (paused here) — Phase 0 spike 2: text layout (Pagewright.Layout) — working, real text renders, stopped mid-polish for a machine switch

**Status: everything described below is built, builds clean, and all 15 tests pass. Stopping now
at the user's request, to resume on another machine — not because anything is broken.**

### What's done

Built `Pagewright.Layout` from scratch per DESIGN.md section 8 / section 9 spike 2 ("render a
justified two-column text frame with a mix of fonts, compare to a Publisher-generated PDF"):

- **`LineBreaking/SimpleLineBreaker.cs`** — "UAX 14 basics," written directly rather than taking a
  dependency. Researched alternatives first: the only .NET package matching UAX #14 is
  **Uax14Net**, but it targets `net10.0` only (we're on `net8.0`) and its linked GitHub repo
  (`routersys/Uax14Net`) 404s, so its claimed MIT license can't be verified against source — not
  something to depend on. Wrote a deliberately scoped breaker instead: break after space/tab
  (consumed), break after a hyphen between letters/digits (retained), mandatory break at CR/LF.
  Out of scope: scripts with no spaces (CJK, Thai, ...) — not in this corpus.
- **`Fonts/FontResolver.cs`** — exact font name via `SKFontManager.Default.MatchFamily`, else a
  `Calibri` fallback; returns whether what it found was a substitution, so callers can surface it
  (section 8: "never substitute silently"). The actual `.config.json` substitution table and
  "missing fonts" panel are phase-1 editor UI, not built.
- **`FrameLayoutEngine.cs`** — the real engine: tokenises a paragraph's runs into line-breakable
  "tokens" (each possibly multiple "atoms" if a token spans a run/style boundary), shapes each atom
  via **`SkiaSharp.HarfBuzz`'s `SKShaper`** (added as a package — MIT, same SkiaSharp version
  4.159.0 already in use; confirmed by a quick scratch probe that its output `Points` are already
  scaled to the requested `SKFont` size, so no extra unit conversion is needed), then greedily
  packs tokens into lines against the frame's column width. Handles: paragraph alignment
  (left/centre/right/**justify** — stretches the gap after each word's trailing space atom to fill
  the line), line spacing, space before/after, left/right/first-line indents, multi-column flow
  within one frame, overflow detection (stops cleanly and sets `Overflowed = true` rather than
  drawing past the frame), and `AutofitMode.ShrinkOnOverflow` (re-lays-out at 5%-smaller font
  scale steps down to a 50% floor until it fits or gives up).
  - **Gotcha resolved (justify):** first implementation treated a whole "word + trailing space" as
    one token and used an `IsWhitespaceOnly` flag to find "gaps" to stretch — but since the space
    is fused onto the end of the word's own token, that flag was never true for ordinary prose, so
    `gaps` was always 0 and justify silently did nothing (lines measured ~85-95% of the column
    width in testing instead of exactly 100%). Fixed by always shaping a token's trailing single
    space/tab as its *own* atom (never fused with the preceding word by HarfBuzz), and tracking
    `Token.HasTrailingSpace` from that atom instead. Caught by a test asserting justified lines
    reach ~100% of the column width, not just "doesn't crash" — worth remembering that a layout
    engine can produce plausible-looking, fully wrong output that a naive test wouldn't catch.
  - **Finding from real corpus text, not a bug in the usual sense:** Publisher's native format
    represents a paragraph break as a **literal bare `\r` character inside its own `insertText`
    call** (confirmed by inspecting the raw bridge JSON for `Utilities Carousel Scenarios.pub` —
    e.g. `"\r"` appears standalone, mid-stream, char code `0x0D`), not only via `closeParagraph`.
    First pass shaped that `\r` through HarfBuzz like ordinary text, and the resolved font's
    `.notdef` glyph for a control character rendered as a visible "tofu" box after almost every
    line in the corpus — visible in `corpus-render/*.png` before the fix. Fixed by treating `\r`
    and `\n` the same way as `\t` already was: no shaping, zero advance, marked as a "trailing
    space" so the existing end-of-line trim drops it. Confirms the point of actually rendering
    against real files rather than only synthetic test strings — this would not have been found
    from invented test text alone.
- **Wired into `Pagewright.Render/PageRenderer.cs`**, replacing the old plain-`SKFont.DrawText`
  placeholder: `RenderText` now calls `FrameLayoutEngine.Layout` and draws each `GlyphRun` as an
  `SKTextBlob` via `SKTextBlobBuilder.AddPositionedRun` (confirmed via reflection against the
  installed SkiaSharp version — API differs across versions, so checked rather than guessed).
  Underlines draw as a separate line under the run's own width.

### Verified

- **15/15 tests pass** (4 new in `FrameLayoutEngineTests.cs`): a synthetic justified two-column
  mixed-font case (the literal spike 2 scenario) with lines measured to confirm they reach the
  column width; an unknown-font-name case asserting a substitution gets recorded rather than
  failing silently; a too-small autofit frame asserting the scale actually drops; and a real
  corpus file (`Packets and Rules.pub`) laid out without throwing.
- **Ran the real corpus through it** (`CorpusRunner`, same as last entry, now rendering with real
  shaped text instead of the placeholder): all 7 files still render, 1–20 pages each. Eyeballed
  `corpus-render/*.png` for three files by hand (no reference-PDF comparison tool available in
  this session — `pdftoppm`/poppler-utils isn't installed, so `Read`'s PDF support couldn't
  rasterise `TestDocuments/*.pdf` for a side-by-side; still outstanding, see below):
  - `Utilities Carousel Scenarios.pub` — clean, correctly wrapped, centred, bold condensed
    heading-style text, no artefacts after the `\r` fix. Good.
  - `Packets and Rules.pub` — same, multiple short labelled fields, all legible and well-placed.
  - `Protocol Chain Reaction.pub` / `Roadmap of the Internet.pub` — mostly good, but one frame in
    each rendered a single huge word ("http...", "Router Node A") filling almost the whole page at
    a very large font size before apparently hitting overflow. Not yet diagnosed: could be a
    genuinely huge heading/diagram-label font size in the source document (plausible — these are a
    network-diagram worksheet and a protocol poster, both the kind of document with big callout
    labels), or could be a real mapping issue (frame size or font size misread from the bridge
    JSON for that particular frame). **Not root-caused yet — see "Next steps."**

### Per DESIGN.md section 9's decision gate

"If the spikes pass, continue. If text layout fidelity is far off, stop and report before building
the editor." Verdict so far, based on the eyeballing above: **looks like a pass** — real paragraph
text from real files wraps, aligns, and justifies correctly and legibly in the two files checked
closely, which is the core risk the spike exists to test. The two oversized-heading frames are a
flagged open question, not evidence the engine itself is broken (plain body text in those same
files, where visible, looked fine too). Treat this as provisional until root-caused.

### Next steps (in priority order, for whoever picks this up)

1. **Root-cause the two oversized-heading frames** (`Protocol Chain Reaction.pub`,
   `Roadmap of the Internet.pub`) — check the raw bridge JSON's `startTextObject`/`openSpan`
   props for those specific frames (the scratch `dumpjson` tool and its output in
   `%TEMP%\claude\s\...\scratchpad\dumpjson\*.json` did this before, but that's a session-temp
   path that won't exist on another machine — rebuild it or just add a quick debug print to
   `PubImporter` or `FrameLayoutEngine` instead) against what the reference PDF actually shows for
   that frame, to tell "real huge heading" from "a units/mapping bug."
2. **Get a PDF-rasterising tool working** (install poppler-utils, or find another way) so
   `corpus-render/*.pdf` can actually be compared against `TestDocuments/*.pdf` side by side —
   right now comparison is screenshot-of-PNG-only, which is weaker evidence than it should be for
   a fidelity spike.
3. Once (1) and (2) are done and the result still looks like a pass: update this entry (or add a
   new one) with a clear go/no-go verdict per the design doc's decision gate, then move to Phase 1
   (DESIGN.md section 9) — open/view/convert, starting from what's already wired into
   `Pagewright.App` (Open .pub / page navigation, from the previous entry) plus this layout engine.
4. Not started, lower priority than the above: hyphenation/mid-word breaking for an overlong
   single word, tabs beyond a fixed 36pt stop, bullets/numbering, drop caps, caret/selection/
   hit-testing, and the font-substitution `.config.json` + "missing fonts" panel UI (section 8).
   None of these are spike-level risk — they're phase 1/2 editor features built on top of what's
   here now.

### Uncommitted at the point of pausing

All of `src/Pagewright.Layout/*`, the `PageRenderer.cs` change, the `SkiaSharp.HarfBuzz` package
reference, and `tests/Pagewright.Tests/FrameLayoutEngineTests.cs` are **about to be committed** in
the same session, right after this PROGRESS.md entry — check `git log`/`git status` on whichever
machine picks this up to confirm that commit landed; if not, the working tree described above is
exactly this state.

## 2026-12-14 (latest) — Managed mapper (section 6.2): real .pub files now open in the app

You asked for `Pagewright.ico` to be wired in, then to proceed — "proceed" being the mapper I'd
proposed as the next step after the native-bridge spike. Both are done, and the result is the
first real end-to-end milestone: **your own `.pub` files now open and render in Pagewright.**

**Icon:** added `<ApplicationIcon>`/`<Resource>` to `Pagewright.App.csproj` and `Icon="Pagewright.ico"`
to the `<Window>` in `MainWindow.xaml`. Verified live via screenshot — shows in the title bar and taskbar.

**`PubImporter` (new, `src/Pagewright.Import.Pub/PubImporter.cs`)** — the mapper from the native
bridge's flat JSON call stream to a `Publication`. Before writing it, dumped the raw bridge JSON
for all 7 corpus files (a throwaway scratch console app, inspected with Node one-liners since
`jq`/a working `python3` weren't on hand) to see what librevenge/libmspub actually emit for real
Publisher files, not just what the libraries' docs suggest. Two findings shaped the design:

- **The corpus's entire op vocabulary is only 18 ops** (`startDocument/endDocument`,
  `startPage/endPage`, `setStyle`, `setDocumentMetaData`, `drawPolygon`, `drawPath`,
  `startTextObject/endTextObject`, `openParagraph/closeParagraph`, `openSpan/closeSpan`,
  `insertText`, `insertSpace`, `startLayer/endLayer`) — no `drawGraphicObject`, no tables, no
  WordArt in this corpus. So the mapper is a straightforward sequential walk, not the bigger
  state machine section 6.2 implies might be needed.
- **Images aren't a dedicated call.** A full-bleed picture comes through as
  `setStyle{draw:fill:"bitmap", draw:fill-image:<base64>, librevenge:mime-type:...}` immediately
  followed by a `drawPolygon`/`drawPath` whose bounds *are* the image's placement — the "shape"
  that gets the bitmap fill. The mapper watches for exactly this (`IsBitmapFill`) rather than
  waiting for a call that, for this format, never comes.

Mapping rules implemented: `setStyle` replaces a wholesale "current style" dictionary (each
`setStyle` carries full state, not a diff, confirmed from the dumps); `drawPolygon`/`drawPath`
becomes a `PictureFrame`+`MediaItem` (bitmap fill present), a `LineFrame` (exactly a 2-point
stroke-only path — how plain rule lines come through), an axis-aligned-rectangle `ShapeFrame`
(4-point rectangular polygon, common enough to special-case instead of always falling back to a
custom path), or a general `ShapeFrame`+`PathData` otherwise; `startTextObject`/`endTextObject`
brackets a `Story`, with `openParagraph`/`openSpan` mapping `fo:text-align` and
`font-name`/`font-size`/`color` onto `ParagraphStyle`/`CharacterStyle` overrides. Lengths come
through as unit-suffixed strings (`"8.2677in"`, `"39pt"`) — new `LengthParsing.cs` converts
`in`/`pt`/`cm`/`twip` to points, falling back to a bare-number parse. Anything not recognised
(an op, a path action, a fill mode, layers) adds an `ImportWarning` to the `Publication`'s
`ImportReport` instead of being dropped — per section 6.2's "never fail silently." A hard bridge
failure (status != OK) throws the new `PubImportException`, kept distinct from the soft-warning
case of a `Publication` that imported but has gaps.

**Tests** (`PubImporterTests.cs`, 4 new, 11 total passing): every corpus file produces non-empty
pages; the text-heavy "Utilities Carousel Scenarios.pub" round-trips real sentences ("hard drive")
into `Story`/`Paragraph`/`Run` text; the image-only "Grumpy Cat for Printing.pub" produces a
decodable `PictureFrame` with real PNG bytes; garbage bytes throw `PubImportException` rather than
anything worse.

**`Pagewright.App` wired up with Open .pub / page navigation** — added an "Open .pub..." button,
previous/next-page buttons and a page indicator to `MainWindow`. Opening a file runs it through
`PubImporter` and swaps in the result as the window's `Publication`, rendered by the same
`PageRenderer` as everything else. Import-report warnings (if any) show in a message box.
**Verified live** (screenshot, same PowerShell/`Graphics.CopyFromScreen` workaround as before,
driving the Win32 open-file dialog via simulated keystrokes since there's still no computer-use
tool this session): opened "Utilities Carousel Scenarios.pub" — correctly showed 3 pages, real
worksheet text ("Your hard drive is almost full: which utility could help?"), and the divider
line between questions, all rendered from the actual file. Opened "Grumpy Cat for Printing.pub" —
the embedded photo (with its overlaid numbered facial-landmark lines) rendered correctly as a
`PictureFrame`.

**`tools/CorpusRunner` extended** with a second pass: after the existing raw-bridge-call report,
every file that parses now also goes through the *full* pipeline (`PubImporter` → `PageRenderer`
→ PNG per page + a PDF), written to `corpus-render/` next to the CSV. This is not yet section 9's
real phase-1 fidelity tool (no structural-similarity score against the reference PDF, no HTML
contact sheet) — just the rendering half, so output can be eyeballed next to `TestDocuments/`'s
reference PDFs by hand. Ran it: **all 7 files render through the full pipeline**, 1–20 pages each,
only 1 `ImportReport` warning across the whole corpus (a page-size-mismatch note on "Roadmap of
the Internet.pub", whose pages aren't all the same size — expected given the mapper currently
takes the document's page size from page 1 only, see below).

### Not yet done (updated)

- **Multi-page-size documents** — `Publication` has one page size for the whole document (section
  5 as built). A `.pub` file whose pages vary in size (seen once in the corpus) keeps page 1's
  size for every page and logs a warning; revisit if this turns out to matter beyond the one case.
- **Deployment/packaging for the native DLL** — unchanged from the previous entry, still a
  dev-only directory-walk hack.
- **Text layout spike (section 9, spike 2)** — still not started. `PubImporter` now produces real
  `Story`/`Paragraph`/`Run` text from real files, which makes this the natural next step: there's
  now genuine imported text to lay out, rather than only placeholder strings.
- **Section 6.3 fidelity gaps not yet exercised by this corpus** — tables, WordArt, BorderArt,
  autofit, linked text frames, layers-as-a-real-concept (currently flattened with a one-time
  warning). None of the 7 corpus files use most of these, so the mapper's handling of them is
  mostly "falls through to an `ImportReport` warning," untested against a real file. Worth adding
  corpus files that exercise them if/when available.
- **Font substitution (section 8)** — still not started.

## 2026-12-14 (later) — Phase 0 spike 1: native bridge, against real corpus files — 7/7 parse

You added 7 real `.pub`+`.pdf` pairs to `TestDocuments/` (newsletters/worksheets, mixed text and
embedded images) and approved the MSYS2 approach flagged in the previous entry. Built on it immediately.

**MSYS2 toolchain installed** (not part of the repo — a one-time machine setup, documented in
`native/README.md` for anyone else setting this up): installed to `C:\msys64` via the official
installer run non-interactively. Used the **`ucrt64`** environment (GCC + Universal CRT), not the
legacy `mingw64` — turns out **libmspub isn't packaged for legacy `mingw64` at all**, only for
`ucrt64`/`clang64`/`clangarm64`. `ucrt64` also happens to be the better fit anyway: UCRT is the
same C runtime .NET itself uses on Windows, unlike old `msvcrt.dll`. Packages installed:
`mingw-w64-ucrt-x86_64-{gcc,cmake,ninja,libmspub,nlohmann-json}` (librevenge comes along as
libmspub's dependency). A few individual package downloads failed once each with "self-signed
certificate in certificate chain" from `mirror.msys2.org` — a TLS-inspecting proxy on this network
rejecting some but not all mirrors in the pool; pacman's own mirror-skipping handled it and
everything still installed. Flagging it only so it's not mistaken for a real problem if seen again.

**`native/mspub-bridge` implemented and built**, per DESIGN.md section 6.1:
- `bridge.h`/`bridge.cpp`: the exact C ABI the design doc specifies (`mspub_import`, `mspub_free`), wrapping `librevenge::RVNGStringStream` + `libmspub::MSPUBDocument::isSupported`/`parse` in a try/catch that turns any native exception into a status code + message rather than crashing the process.
- `JsonRecordingDrawingInterface`: implements all ~40 pure virtual methods of `librevenge::RVNGDrawingInterface` by recording each call's name and a generic JSON conversion of its `RVNGPropertyList` (walking `Iter`, recursing into nested property-list-vectors). `insertText` is the one special case (it takes a plain string, not a property list). Binary data (embedded images) comes out already base64-encoded "for free," because `RVNGProperty::getStr()` on a binary property already returns that — matches section 6.1's "embedded images are emitted as base64 plus MIME type" with no extra code.
- `CMakeLists.txt` + `cmake/CopyRuntimeDeps.cmake`: builds with Ninja via the `ucrt64` GCC, and a post-build step runs `ldd` on the fresh DLL and copies every non-OS runtime dependency next to it (`libmspub-0.1.dll`, `librevenge-0.0.dll`, `librevenge-stream-0.0.dll`, ICU × 3, zlib, and the MinGW runtime trio `libstdc++-6.dll`/`libgcc_s_seh-1.dll`/`libwinpthread-1.dll` — about 41 MB total, `libicudt78.dll`'s ICU data alone being 33 MB of it).
  - **Gotcha resolved:** that copy step runs CMake's own `file(COPY ...)`, but `ldd` (an MSYS program) prints POSIX-style paths (`/ucrt64/bin/foo.dll`), which plain Win32 `file(COPY)` can't open directly. Fixed by translating `/ucrt64/...` → `C:\msys64\ucrt64\...` in the script before copying.

**Managed side** (`Pagewright.Import.Pub`):
- `NativeBridge` (internal): `[LibraryImport]` P/Invoke declarations for `mspub_import`/`mspub_free`, plus a `NativeLibrary.SetDllImportResolver` hook that finds `mspubbridge.dll` by walking up from the running app's folder looking for `native/mspub-bridge/build/bin` (overridable via `PAGEWRIGHT_NATIVE_BRIDGE_DIR`). **This is a dev-convenience hack, not a deployment story** — see "Not yet done."
- `MspubBridge` (public): safe wrapper — marshals the byte array in, copies the native UTF-8 strings out, always frees the native memory (even on the exception/early-return paths), returns an `MspubImportResult` record instead of throwing for ordinary "this didn't parse" outcomes.
- Required `<AllowUnsafeBlocks>true</AllowUnsafeBlocks>` in `Pagewright.Import.Pub.csproj` — `[LibraryImport]`'s source-generated marshalling needs it even though no code here uses `unsafe` directly.

**`tools/CorpusRunner` implemented**: reads every `.pub` in `TestDocuments/` (or a directory passed as an argument), calls the bridge, and reports call counts + a JSON-size + top-5-op-frequency summary per file, writing a CSV. This is deliberately *not* the full fidelity-scoring tool section 9 describes for phase 1 (render-and-compare against the reference PDF) — that needs the managed mapper (section 6.2) and `Pagewright.Render` wired together, which doesn't exist yet. It's exactly what spike 1 asks for: "import every corpus file, dump command streams, count how many parse."

### Result: **7/7 real `.pub` files parsed successfully.**

```
Data Storage Museum Activity.pub   — 19 calls,  324,663 JSON bytes (large embedded image)
Grumpy Cat for Printing.pub        —  7 calls, 1,254,222 JSON bytes (almost entirely one big embedded image)
Packets and Rules.pub              — 215 calls,  14,859 JSON bytes (text-heavy)
Protocol Chain Reaction.pub        — 235 calls,  20,113 JSON bytes (text-heavy, multi-page)
RAID Roleplay Cards.pub            — 121 calls,   9,640 JSON bytes
Roadmap of the Internet.pub        — 225 calls,  21,722 JSON bytes (text-heavy, multi-page)
Utilities Carousel Scenarios.pub   —  84 calls,   7,255 JSON bytes
```

Per DESIGN.md section 9's phase-0 decision gate ("if the spikes pass, continue"): **this spike
passes.** All 7 files produced a usable command stream; nothing crashed; nothing came back
unsupported. This is only evidence that libmspub-via-this-bridge *parses* these files, though —
it says nothing yet about layout fidelity (spike 2, not started) or about how well the *mapping*
from this flattened call stream to Pagewright's `Frame`/`Story` model will hold up (section 6.2,
not started) — a call stream with calls doesn't guarantee a clean mapping, especially the
two image-heavy files, which barely called into the drawing interface at all (7 and 19 calls) and
might turn out to be "one big raster behind a text box" rather than anything with real structure
to edit. Worth checking once the mapper exists.

**Tests:** added `MspubBridgeTests` (2 new, 7 total passing) — imports every file in
`TestDocuments/` and asserts success (skips cleanly if the folder's empty, so a fresh checkout
without corpus files doesn't fail), plus a garbage-bytes-in test asserting the bridge fails
cleanly (`UnsupportedFormat` status, non-empty error message) rather than crashing.

**Docs added:** `native/README.md` (full build toolchain, prerequisites, the vcpkg-doesn't-have-it
deviation, what's verified so far, licensing) and `THIRD-PARTY-NOTICES.md` (SkiaSharp, HarfBuzzSharp,
libmspub, librevenge, nlohmann/json — licenses and how each is used).

### Not yet done (updated)

- **Managed mapper (section 6.2)** — turning the JSON command stream into a `Publication` (frames, stories, media). This is the next real piece of work and is substantial: grouping consecutive text calls into `TextFrame`+`Story`, mapping `drawGraphicObject` calls to `PictureFrame`+`MediaItem`, building an `ImportReport` for anything unmapped (WordArt, BorderArt, autofit, linked frames, tables — section 6.3), and resolving font names (section 8, still also not started).
- **Deployment/packaging for the native DLL.** Right now `mspubbridge.dll` and friends are found by walking up the directory tree looking for the CMake build output — fine for developing inside this repo, useless for anything shipped to another machine. Needs a real step (post-build copy into `Pagewright.App`'s output, or an installer) before this goes anywhere else.
- Text layout spike (section 9, spike 2) — still not started; still the other go/no-go gate, still recommended next or in parallel with the mapper above.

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
