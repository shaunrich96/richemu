# RichEMU App Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** A complete Windows app playing NES, SNES, Genesis, N64 and PSP, with library, remapping, achievements and shortcuts.

**Architecture:** Every engine implements `IEmulatorCore`. The library (Avalonia) and the player (SDL3) are one executable running as separate processes, sharing a SQLite database and JSON settings.

**Tech Stack:** .NET 10, Avalonia 12, SDL3, SkiaSharp, SQLite, rcheevos 12.5, xUnit, ares v148, PPSSPP v2.0.2.

**Spec:** docs/superpowers/specs/2027-01-01-richemu-design.md

## Global Constraints
- Target `net10.0`; publish `win-x64`, self-contained.
- ROM files are only ever opened read-only.
- All data is under `%APPDATA%/RichEMU`; `RICHEMU_HOME` overrides it in tests.
- All file replacements: write temp file, flush, rename.
- User agent `RichEMU/<version>`; no personal data in any request.
- Each task: write its tests, see them fail, implement, see them pass, commit.

## Review Focus
- Controller unplugged mid-game: pause, resume on reconnect, no stuck buttons (Task 4).
- Two ROMs with the same title: distinct shortcuts and saves (Tasks 5, 8).
- Process killed during a save: previous save intact (Task 3).
- ROM moved after a shortcut was made: a clear message, not a silent exit (Task 8).
- Non-ASCII ROM paths: load through every engine (Task 2).

## Files
`src/RichEmu.Core` (interfaces, input, saves), `src/RichEmu.Native`, `src/RichEmu.Library` (scan, metadata, database), `src/RichEmu.Achievements`, `src/RichEmu.Player`, `src/RichEmu.App` (entry point, screens, shortcuts), `tests/RichEmu.Tests`, `native/` (engine libraries, rcheevos).

### Task 1: Solution and engine contract
**Produces:**
```csharp
enum SystemId { Nes, Snes, Genesis, N64, Psp }
interface IEmulatorCore : IDisposable {
  SystemId System { get; } double FramesPerSecond { get; } int SampleRate { get; }
  void Load(string romPath, CorePaths paths);
  void RunFrame(IInputState input);
  VideoFrame Video { get; }                 // BGRA pixels, Width, Height, Stride, Aspect
  int ReadAudio(Span<short> stereo);
  byte[] SaveState(); void LoadState(ReadOnlySpan<byte> state);
  Span<byte> SaveRam { get; }
  int ReadMemory(uint address, Span<byte> destination);   // RetroAchievements addressing
  void Reset(); }
interface IInputState { bool Button(int player, EmuButton b); short Axis(int player, EmuAxis a); }
static class CoreFactory { static IEmulatorCore Create(SystemId system); }
```
- [ ] Test: `CoreFactory.Create` returns an engine for all five systems.
- [ ] `git init`, solution, projects, `.gitignore` covering ROMs, saves and build output.

### Task 2: ares engine library and host
**Produces:** `native/include/richemu_core.h` (C interface), `librichemu_ares`, `NativeCore : IEmulatorCore`, `NativeCore(SystemId system, string libraryPath)`.
- [ ] Tests, using small homebrew ROMs assembled in the test project: 60 frames give a non-blank frame; a held button changes the picture; audio produces samples; save state, 30 frames, load state, 30 frames gives an identical frame; path `Pokémon ゲーム.nes` loads; a damaged ROM returns an error.
- [ ] NES first, then SNES, Genesis and N64 through the same library.

### Task 2b: PPSSPP engine library
**Produces:** `librichemu_ppsspp` with the same C interface.
- [ ] The Task 2 tests against a homebrew PSP program; battery saves go to RichEMU's folder; damaged CSO returns an error.

### Task 3: Player window, pause menu, saves
**Produces:** `PlayerHost.Run(PlayRequest request) -> int`; `SaveStore.Write(string gameId, ReadOnlySpan<byte>)`, `SaveStore.Read(string gameId)`.
- [ ] Tests: a write interrupted before rename leaves the old save; a changed SaveRam is flushed within 5 s; aspect, integer and stretch rectangles for 256x224 on 1920x1080; menu navigation by controller for all eight entries.
- [ ] Implement SDL window, audio-paced timing, Skia overlay, 10 state slots.

### Task 4: Controller mapping and remapping
**Produces:** `PadInput` (button, or axis with direction), `Binding(EmuControl, IReadOnlyList<PadInput>)`, `MappingProfile`, `MappingStore.Resolve(string padGuid, int player, SystemId, string? gameId) -> MappingProfile`, `RemapSession.Capture(PadInput) -> CaptureResult { Bound, Conflict }`, `RemapSession.Resolve(ConflictChoice { Swap, Both, Cancel })`.
- [ ] Tests: every cell of the spec's default table; game beats system beats default; Swap, Both and Cancel; several inputs on one control; a trigger and a stick direction bound as buttons; dead zone, sensitivity, inversion, trigger threshold; turbo; pause hotkey refuses to be empty and fires only after 0.5 s; reset at three levels; profiles survive a restart; unplug releases all inputs and pauses; a held button is ignored when capture opens.
- [ ] Implement with an SDL virtual gamepad in the tests, then the remap screen with live test view, in both library and pause menu. Keyboard uses the same types.

### Task 5: Scanning and identification
**Produces:** `LibraryScanner.ScanAsync(IEnumerable<string> folders, IProgress<ScanProgress>, CancellationToken)`, `RomHasher.Hash(Stream, SystemId)`, `LibraryDb`, `Game` with a stable id from the content hash.
- [ ] Tests: iNES and 512-byte SNES headers ignored; .z64, .n64 and .v64 of one ROM hash the same; PSP serial read from PARAM.SFO; zip entries; unknown ROM uses cleaned file name; rescan keeps hand edits; missing file marked missing, not deleted; ROM bytes and modified time unchanged.

### Task 6: Metadata and artwork
**Produces:** `IMetadataSource.FindAsync(Game, CancellationToken)`, `ArtworkCache`.
- [ ] Tests against recorded responses: field merge; thumbnail name escaping for `&*/:<>?\|"`; 404 falls back to other regions then a generated tile; non-video-game Wikipedia pages rejected; offline gives cached data; at most 4 requests at a time.

### Task 7: RetroAchievements
**Produces:** `AchievementService.LoginAsync`, `.LoadGameAsync(string romPath, SystemId)`, `.DoFrame()`, `.Achievements`, event `Unlocked`.
- [ ] Build rcheevos for macOS (clang) and Windows (Zig). C# wrapper over `rc_client`, hardcore disabled.
- [ ] Tests against a local fake server: login, game load, unlock on a memory change fires once, token stored without password, server down still lets the game run.

### Task 8: Library screens and desktop shortcuts
**Produces:** `ShortcutService.Create(Game) -> string path`, `IconBuilder.Build(Stream image) -> byte[] ico`, `--play <id>`.
- [ ] Tests: .ico holds 16, 32, 48 and 256 px; illegal characters removed; same titles get distinct names; `--play` opens the player without the library; missing ROM shows the locate prompt.
- [ ] Build grid, details page, search, filters, settings and trophies, all usable with only a controller. Screenshot each.

### Task 9: Windows package
- [ ] GitHub Actions Windows job producing `dist/RichEMU-win-x64`; licences and credits in About.
- [ ] Check every native DLL is x64 and its imports are present. Write `docs/windows-checklist.md`: launch, 8BitDo mapping, rumble, shortcut, login, one game per system.
