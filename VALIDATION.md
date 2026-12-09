# Validation

## Version 1.2.4 — .NET 11 and engineering audit fixes

The clean Release build completed with zero warnings and errors. All 72 core tests,
41 Python-driven assertions, 30 standard WPF diagnostics, and four additional
desktop audit checks passed. The earlier 1.2.3 verification run had one spelling
assertion failure. The 1.2.4 serial rerun and installed-application checks passed.

The self-contained x64 installer bundles .NET and Windows Desktop Runtime 11.0.1.
The isolated installation test matched the installed application and core assembly
hashes to the Release manifest, ran the WPF diagnostics, and verified removal
of the test files and registration after uninstall.

Installer SHA-256: `3cc36bf1eac7cb59abdda2a1f95e8b5b36cc2591a1576241243e0725932a7b97`.

## Version 1.2.3 — complete-line sorting and unchanged state

WPF regression coverage now includes partial selections with and without final
newlines, blank lines, selections ending at the following line's start, global
lines extending outside a paged view, and one-step undo. Already-sorted, single-line,
and empty selections are checked for unchanged revision, saved state, selection,
caret, and usable redo history.

## Version 1.2.2 — alphabetical sorting

Sorting selected lines uses the current culture's alphabetical comparison with
capitalization ignored. Original capitalization is preserved, and lines equal
under that comparison retain their original relative order. The existing WPF
regression check covers mixed-case words, equal words with different capitalization,
the selected range's trailing newline, unselected text, and undo.

## Version 1.2.1 — logic audit fixes

All 72 core test cases pass. Added regression coverage verifies .NET-compatible
streaming regex substitutions, bounded replacement output and atomic failure,
zero-width replacement progression including Unicode/end-of-file, atomic piece
metadata on read failure, EPUB strike-through text, and Word text-box extraction.

The WPF suite additionally verifies that rejected backing-store writes leave
the editor and buffer consistent and allow subsequent editing/undo; threshold
changes reload the full document without losing the caret; Unicode paging advances;
sorting preserves line boundaries; forced encoding reloads an existing tab;
cancelled replacement preserves position/history; stale and concurrent settings
saves merge dictionary/history/font changes; and main-window shutdown cancels and
awaits an owned diff export before disposal. The existing spelling, PDF/Office,
image/hex, menus, fonts, save/reopen, undo and diff-virtualization checks also pass.

The 256 MiB benchmark passed: open 0.387 s, search 0.126 s, save 0.204 s,
reopen/comparison 1.480 s, peak working set 55.59 MiB. Results are specific to this
machine and filesystem cache state, not performance guarantees.

The installer is compiled from the optimized self-contained Release/x64 publish.
Its default directory is the system Program Files folder, with administrator
privileges. Isolated installation testing uses an explicit CURRENTUSER override
and temporary destination, preserving the normal Program Files default.

## Version 1.2.0 — spell checking

60 automated cases pass. New core coverage includes words crossing chunk
boundaries, long-token skipping, selected ranges, surrogate pairs, ignored words,
uppercase/numeric/code options, undoable corrections, stale-result rejection,
deletion/no-op corrections, cancellation and range validation.

WPF integration checks use the real Windows English (US) dictionary. They verified
the `mispelled` → `misspelled` suggestion and correction, continued scanning after
a length-changing correction, Ignore all, editor undo, per-language personal words,
preference serialization, selected-range isolation, cancellation, and a native
scan finding an error beyond two million characters. The spelling dialog and menu
were rendered and inspected. No online spell-check service or bundled dictionaries
are used; available languages depend on the Windows installation.

## Version 1.1.5 — GitHub Dark dimmed

Applied the selected sample using Primer Primitives 11.10.0: content #212830,
panels #262C36, menus/buttons #2A313C, foreground #D1D7E0, muted foreground
#9198A1, blue accents #478BE6, orange active-tab rules #EC775C, and GitHub primary
buttons #347D39. C/C++/assembly colors use GitHub's prettylights token values.

The native WPF selection brush is composited to #2C589C (GitHub's alpha selection
over the content surface) to avoid applying alpha twice to selected grid cells.
Disabled menu labels use #9299A2, a one-channel-step increase from the published
muted color, to meet the existing 4.5:1 menu contrast check after native rendering.
The optional light appearance uses GitHub Light tokens. The selected dark mode is
available under **View -> GitHub Dark dimmed**.

## Version 1.1.4 — neutral Graphite

Replaced the green-tinted surfaces, controls and selections with true neutral
grays. Editor #292929, menus #343434, text #E3E3E3, selections #535353 and silver
accents #C9C9C9 have equal RGB channels. Syntax uses plum, amber, peach and coral;
comments are warm gray. Diff additions use muted violet and removals use coral.
The brighter text, stronger labels and Clear recent files command are retained.

## Version 1.1.3 — clearer Graphite and recent-file controls

Increased primary text contrast to approximately 11.0:1 on the editor and 9.1:1
on menus, with 5.7:1 on selections. Menus use semibold labels with regular shortcut
text; active tabs are more distinct. Sage accents and richer plum, green, gold and
terracotta syntax colors give the Graphite appearance clearer visual separation.

The new Clear recent files command was exercised through the actual menu event.
It cleared the list without closing document tabs. An isolated persistence check
verified that only recent history changed, preserving font and appearance settings.

## Version 1.1.2 — Graphite Soft

Applied the selected preview palette to the real WPF application: editor #2C2C2B,
chrome #323230, panels #383835, primary text #C2C2B9, secondary text #A6A69A and
silver accents #C4C4B5. C/C++/assembly token colors match the preview; built-in
syntax colors are adapted to the same muted family. Current-line, selected-text,
menu separator, diff, toolbar and dialog colors are coordinated.

Dark menu text contrast is approximately 6.56:1, secondary text 4.79:1, hovered
menu text 5.47:1 and selected text 5.15:1. Existing WPF contrast and interaction
checks passed in both appearances; actual editor/menu/diff renders were inspected.
The dark appearance is labeled **Graphite Soft (dark)** in View. Existing font,
file-opening and large-file features remain covered by the regression suite.

## Version 1.1.1 appearance update

The dark-theme primary text is softened from #DFE8F3 to #B6C0CC and secondary text
from #92A5BC to #8795A7. The same shared brushes cover menus, editor/document text,
diff rows, hex previews and dialogs. Selection backgrounds are darkened to #2C4358
so the softer text remains readable. Primary text contrast is approximately 9.4:1
on the editor, 8.7:1 on menus, 6.1:1 on menu hover, and 5.6:1 on selected rows.
Near-white neutral syntax tokens follow the softer text brush. Accent buttons use
soft text over darker teal surfaces. Printing keeps its black-on-white output.

## Version 1.1.0 regression checks

50 automated cases pass. New coverage includes PDF text/pages, Word runs and
Unicode/table/header text, spreadsheet values, real upstream XLS/XLSB fixtures,
PowerPoint relationship order, OpenDocument spacing, EPUB spine order, archive
listing without extraction, original-file protection, separate text export,
invalid/oversized XML handling, cancellation, BOM-less Unicode/legacy encoding
detection and bounded binary reading.

WPF checks verify an installed font family, point-size conversion, bold/italic,
settings serialization, actual editor/diff typography, printing document settings,
and menu rows no more than 28 DIPs high. Real main-window opening and export checks
passed for PDF, DOCX, XLSX, PPTX, ODT, EPUB, RTF and ZIP listings. Image/hex tabs,
binary paging and normal closing also passed. Rendered previews were inspected.
The print document's font properties are tested; physical printing is not tested.

A new 256 MiB engine benchmark passed: open 0.422 s, search 0.123 s, save 0.232 s,
reopen and diff 1.558 s, peak working set 55.93 MiB. These are machine-specific
engine measurements; document import is a separate path with documented limits.
The earlier 1 GiB results below remain the baseline from version 1.0.0.

## Version 1.0.1 regression checks

- Rendered real dropdowns, nested encoding/language menus and context menus in both
  dark and light themes. Verified normal, disabled, shortcut and highlighted text
  against popup/hover backgrounds at a minimum 4.5:1 contrast ratio, and checked
  that selected-encoding check marks remain visible.
- Verified C, C++ and assembly definitions produce colored tokens for their intended
  categories. Tested automatic filename mapping, real file opening, both themes,
  manual language selection after saving/theme changes, and switching back to Auto.
- Rendered C++ and assembly examples in both themes for visual inspection. Confirmed
  C#, Python, JavaScript, JSON, XML, HTML, CSS and SQL auto-detection still resolves.
- All 31 core tests and WPF editing, paging, undo, diff and close checks passed.
- Inspected the actual published and installed application: version 1.0.1.0,
  app/core configuration **Release**, JIT optimization enabled, process **X64**.
  Installed app/core SHA-256 hashes matched the Release publish manifest. No PDB
  files were present in the installer payload. Silent install, installed-app WPF
  diagnostics and uninstall all passed.

Evidence is saved under `artifacts/ui-tests`, `artifacts/installer-test-results`
and `artifacts/publish/Release/win-x64/release-build.json` in the repository.
The large-file engine benchmark below is from version 1.0.0; the 1.0.1 changes
concern menus, syntax coloring and packaging, and did not change that engine.

Verified on this Windows x64 machine on September 19, 2026, using .NET SDK
10.0.401, runtime 10.0.12, and Inno Setup 7.1.0.

## Automated correctness checks

31 automated core test cases cover randomized edits and undo/redo, disk-piece
boundaries, transactions, Unicode and encoding round trips, mixed newlines,
strict decoding, binary detection, safe-save cancellation, external changes,
unrepresentable characters, literal/regex search, replace-all undo, zero-width
matches, streaming diff alignment and multi-million-character lines.

WPF diagnostics passed for editor-to-buffer updates, undo/redo, save/reopen,
diff-window creation, large-file paging, distant-window edits, cross-window undo,
normal window closing, and virtualized scrolling across 64,002 comparison rows. The same diagnostics also
passed in the installed self-contained application.

An isolated Inno Setup silent installation completed successfully. The installed
application ran its WPF diagnostics. Its uninstaller removed the test application's
files and registration. The application was not left installed by these tests.

## Large-file benchmark

These are engine-process measurements on this machine, not WPF process measurements
or guaranteed performance on other machines. Files are generated immediately before
testing, so filesystem cache state can improve timings. Logs have approximately
1 KiB per line. Memory is process working set, not total OS disk-cache use.

| Measurement | 256 MiB | 1 GiB |
|---|---:|---:|
| Open and index | 0.408 s | 1.541 s |
| Find a sentinel near EOF | 0.224 s | 0.617 s |
| 100 indexed line jumps | 11.05 ms | 10.70 ms |
| Edit, undo and redo | 2.61 ms | 2.36 ms |
| Save edited file | 0.257 s | 0.831 s |
| Reopen saved file and compare | 1.589 s | 5.771 s |
| Managed memory after opening | 1.45 MiB | 2.26 MiB |
| Working set after opening | 33.08 MiB | 42.80 MiB |
| Peak working set, whole run | 54.75 MiB | 59.96 MiB |
| Comparison rows | 261,891 | 1,047,555 |

Each benchmark verified the persisted edit, expected output length, random indexed
line jumps, and an identical diff between the edited buffer and reopened output.
The temporary benchmark input and output files were deleted after verification.
Raw JSON is in `artifacts/benchmarks` in the prepared repository.

## Scope

The editor is built and exercised through programmatic WPF integration tests and
rendered UI inspection. The system print dialog, physical printing, every available
syntax language and every keyboard/input-method combination were not manually
tested. Disk-backed window editing, diff limits, encoding behavior and recovery
limitations are documented in README.md.
