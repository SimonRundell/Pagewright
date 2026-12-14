# Pagewright: Desktop Publishing Tool (working title)

Design document for a Claude Code agent. Owner: Simon Rundell. Status: scoped, not started.

## 1. Purpose

A Windows desktop publishing application that fills the gap left by Microsoft Publisher (end of support October 2026). It must:

1. Open existing Publisher (.pub) files with usable fidelity.
2. Let the user edit those files and create new publications with a Publisher-style workflow.
3. Print to a normal office printer and export PDF.

Out of scope: writing .pub files, CMYK, bleed, ICC colour, professional prepress, VBA/macros, Publisher COM automation.

Private use first. If it proves effective it will be released as open source under MIT.

## 2. Key facts that shape the design

- The .pub format is not publicly documented. A reverse-engineered C++ library, libmspub (Document Liberation Project, MPL 2.0), is what LibreOffice Draw and Scribus use to import Publisher files. It reads Publisher 2000 onward. Versions 95 to 98 are limited.
- Do not rewrite the parser. Wrap libmspub.
- libmspub emits through the librevenge drawing interface (a flattened stream of "draw this" calls). It does not give a rich semantic model. Expect imported files to arrive as positioned shapes, text objects and images. Linked text frames and some style structure may be lost. This is acceptable: the editor works on the imported result.
- The hard problems are text layout fidelity and font handling, not the UI. Spike these first.

## 3. Technology decisions

| Concern | Decision | Reason |
|---|---|---|
| Language / runtime | C# on .NET 8 | User preference |
| UI shell | WPF | Mature, good printing, easy Windows deployment |
| Canvas rendering | SkiaSharp (MIT) via SkiaSharp.Views.WPF | One drawing path for screen, print and PDF, so output matches |
| Text shaping | HarfBuzzSharp (MIT) | Proper shaping and metrics for custom layout |
| PDF export | SkiaSharp SKDocument.CreatePdf | Same renderer as screen |
| Printing | Render pages to bitmaps/XPS at printer DPI via WPF PrintDialog | Normal office printers only |
| Import | Native C++ bridge DLL around libmspub + librevenge | Reuse reverse-engineering |
| Own file format | .pgw (zip container, document.json plus media/) | Open, diffable, easy to version |
| Config | .config.json beside the exe, never inside documents | User convention |
| Docs in code | XML doc comments on all public members | Equivalent of JSDoc/PHPDoc |

Alternatives considered: WinUI 3 (weaker printing story, heavier tooling), Avalonia (cross-platform not needed). Revisit only if the WPF plus Skia spike fails.

## 4. Solution layout

```
Pagewright.sln
  native/mspub-bridge/        C++ CMake project. Builds mspubbridge.dll
  src/Pagewright.Core/        Document model, commands, undo/redo, serialisation
  src/Pagewright.Layout/      Text layout engine, font resolution
  src/Pagewright.Render/      Skia renderer, PDF export, print pipeline
  src/Pagewright.Import.Pub/  P/Invoke wrapper, command stream to model mapper
  src/Pagewright.App/         WPF application
  tools/CorpusRunner/         Console tool: batch import + render + compare
  tests/                      Smoke tests only unless told otherwise
  corpus/                     User-supplied .pub files plus reference PDFs (git-ignored)
```

## 5. Document model (Pagewright.Core)

- `Publication`: page size, orientation, list of `Page`, list of `MasterPage`, style sheet, colour scheme, font scheme, metadata.
- `Page`: master reference, ordered list of `Frame`. Support single pages and two-page spreads.
- `Frame` (abstract): id, x, y, width, height, rotation, z-order, lock flag, fill, line, shadow (simple), group id.
  - `TextFrame`: story reference, columns, margins, autofit mode (none, shrink on overflow), next/previous link.
  - `PictureFrame`: media reference, crop rectangle, fit mode, flip.
  - `ShapeFrame`: preset shape or `SKPath` data, optional text.
  - `LineFrame`: start, end, arrowheads, dash.
  - `TableFrame`: phase 3.
- `Story`: ordered paragraphs of styled runs. A story can flow through a chain of linked `TextFrame`s.
- `ParagraphStyle`, `CharacterStyle`: name, based-on, font, size, colour, spacing, alignment, indents.
- Units: store everything in points (1/72 inch) as `double`. Convert at the UI edge.
- All edits go through `ICommand` objects (execute, undo) so undo/redo is uniform. No direct model mutation from UI code.

## 6. Import pipeline (Pagewright.Import.Pub)

### 6.1 Native bridge

`native/mspub-bridge` builds `mspubbridge.dll` with a small C ABI:

```c
int  mspub_import(const uint8_t* data, size_t length, char** jsonOut, char** errorOut);
void mspub_free(char* p);
```

Internally it runs `libmspub::MSPUBDocument::parse`, with a custom `librevenge::RVNGDrawingInterface` implementation that records every call (startPage, setStyle, drawRectangle, drawPath, startTextObject, openSpan, insertText, drawGraphicObject and so on) into a JSON document. Embedded images are emitted as base64 plus MIME type. Check whether vcpkg already carries libmspub and librevenge. If not, build both from source with CMake and document the steps in `native/README.md`.

### 6.2 Managed mapper

`PubImporter.Import(byte[] data)` returns a `Publication`:

1. Parse the JSON command stream.
2. Map each drawing call to a `Frame`. Group consecutive text calls into `TextFrame`s with a `Story`.
3. Map embedded graphics to `PictureFrame`s and store bytes in the media table.
4. Record every unmapped or approximated construct in an `ImportReport` (list of warnings with page and object). Show the report to the user after opening. Never fail silently.
5. Font names are kept as written in the file and resolved later (section 8).

### 6.3 Known fidelity risks to report, not hide

WordArt, BorderArt, text autofit, linked frames, tables, Publisher 2013+ features, and missing fonts. The import report must name which of these were hit.

## 7. Rendering, printing, PDF (Pagewright.Render)

- One `PageRenderer` draws a `Page` onto any `SKCanvas`.
- Screen: Skia surface inside a WPF control, zoom and pan, rulers, guides, grid.
- PDF: `SKDocument.CreatePdf`, one page per publication page (spreads optional).
- Print: render at printer DPI, send through standard Windows print dialog. No bleed, no crop marks, no CMYK.
- Print options for the Publisher workflow: multiple pages per sheet, and **booklet imposition** (fold-and-staple ordering for duplex printers). Booklet printing is a core Publisher habit, so build it in phase 3.

## 8. Text layout and fonts (Pagewright.Layout)

This is the riskiest component. Build it as a standalone library with its own spike.

- Line breaking: implement Unicode UAX 14 basics. Evaluate an existing MIT-licensed library before writing one.
- Shaping and metrics: HarfBuzzSharp plus Skia typefaces.
- Features needed: paragraph alignment (left, centre, right, justify), line spacing, space before/after, indents, tabs, bullets/numbering, drop caps (phase 3), columns, text overflow detection, flow between linked frames, autofit shrink.
- Caret, selection and hit-testing driven from the layout result. Basic IME support only.
- Font resolution: exact name, then user-editable substitution table in `.config.json`, then a safe fallback. Show a "missing fonts" panel on open listing substitutions. Never substitute silently.

## 9. Editor feature plan (Pagewright.App)

### Phase 0: spikes (go/no-go)
1. Build the native bridge, import every corpus file, dump command streams. Count how many files parse.
2. Text layout spike: render a justified two-column text frame with a mix of fonts, compare to a Publisher-generated PDF.
3. WPF plus Skia canvas at 60 fps with 200 objects, then export the same page to PDF and print it.

Decision gate: if the spikes pass, continue. If text layout fidelity is far off, stop and report before building the editor.

### Phase 1: open, view, convert
- Open .pub, show pages in a thumbnail strip and main view.
- Import report panel and missing fonts panel.
- Export PDF, print, save as .pgw.
- CorpusRunner: batch import, render each page to PNG, compare against the supplied reference PDF page (structural similarity score), write a CSV and an HTML contact sheet. This is the fidelity yardstick for the whole project.

### Phase 2: core editor
- Select, move, resize, rotate, multi-select, group, z-order, align and distribute.
- Rulers, drag-out guides, snap to guides and grid, margin and column guides.
- Text frames: type directly, character and paragraph formatting, styles, frame linking and overflow indicator.
- Picture frames: insert, crop, fit, replace.
- Shapes and lines with fill and outline. Colour picker with document swatches.
- Master pages (backgrounds, headers, footers, page-number field).
- Add, delete, duplicate and reorder pages. Page size presets (A4, A5, A3, letter, business card, trifold).
- Undo/redo, autosave, recent files.

### Phase 3: Publisher workflow
- Templates gallery (own templates in `.pgw`, start with newsletter, flyer, poster, booklet, card, tri-fold).
- Booklet and multi-up printing.
- Tables, text effects (outline, shadow, simple WordArt-like text on path), borders and frames.
- Colour schemes and font schemes applied across a publication.
- Pack-and-go: copy publication plus media to a folder.
- Basic mail merge from CSV (stretch).

### Phase 4: polish
Accessibility checks (alt text on pictures, reading order for PDF tags if feasible), keyboard shortcuts matching Publisher where sensible, installer.

## 10. Licensing

- Project is private for now. When released it is MIT. Add a `LICENSE` file at that point.
- libmspub is MPL 2.0 and librevenge is MPL 2.0 or LGPL 2.1+ (verify both at build time). Keep them in the separate native DLL, preserve their notices, and publish any changes made to their source files. This is compatible with an MIT application that loads the DLL.
- SkiaSharp and HarfBuzzSharp are MIT. Check any line-breaking library chosen later.
- Add `THIRD-PARTY-NOTICES.md` listing each dependency, its licence and a link to the licence text.
- Do not copy code from Scribus or LibreOffice (GPL/MPL mix) into the managed code.

## 11. Testing approach

Smoke test only unless the owner asks for more: app launches, a corpus file opens, a page renders, PDF export produces a non-empty file, print preview opens, save and reload round-trips a small `.pgw`. The owner supervises all other testing. CorpusRunner is a manual tool the owner runs, not an automated gate. Suggest automated tests where they would help, but do not build large end-to-end suites unprompted.

## 12. Inputs needed from the owner

- A corpus of real .pub files (aim for 30 to 50: newsletters, posters, booklets, forms, different Publisher years).
- For each, a PDF exported from Publisher while it is still available. This is the reference for fidelity scoring.
- A list of fonts used in those files and which are installed on the target machines.
- A ranked list of the Publisher features used most often day to day. This reorders phases 2 and 3.

## 13. Risks

| Risk | Impact | Mitigation |
|---|---|---|
| Text layout never matches Publisher closely | High | Phase 0 spike and decision gate, corpus scoring |
| libmspub flattens structure | Medium | Accept object-level editing, report losses |
| Native build on Windows is awkward | Medium | Spike first, document build, pin versions |
| Scope creep toward full Publisher parity | High | Phases are gated, section 1 out-of-scope list is binding |
| Newer .pub versions parse poorly | Medium | Corpus shows real exposure before committing |
