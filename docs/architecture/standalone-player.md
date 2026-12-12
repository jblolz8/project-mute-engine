# Standalone `.mpak` Game Player & Release Distribution Architecture

## 1. Design Philosophy (Ren'Py-Inspired Appliance + Artist Skinning)

Project Mute Engine ships standalone visual novels as **zero-config, self-contained Release Bundles** that work on minute 1 with a polished built-in VN shell, while allowing artists to customize visual identity through **drop-in art & font overrides** (`assets/ui/`, `assets/fonts/`, and `project.mute.json`) without maintaining a UI layout scripting language.

### Non-Negotiable Invariants Preserved
- **Dual Vulkan 1.3 + OpenGL 4.1 Core fallback** (`MuteImGuiRenderHost` + `MuteRendererTextureCache<THandle>`).
- **Headless, GPU-free `MuteEngine.Core`** for deterministic unit testing of VFS, Rollback, Save/Load, `persistent.json`, and `.mcredits`.
- **Pure-managed `SixLabors.ImageSharp`** image decoding with zero platform-locked image DLLs.
- **Single-window Mute Studio** untouched in ergonomics; runtime code shared via `MuteEngine.Runtime`.

---

## 2. Release Artifact Topology (Export Model A)

Exporting a release from Studio produces a self-contained folder with **zero `.NET SDK` required** on the author's machine (copying a pre-built `MuteEngine.Player` runtime template):

```text
<GameTitle>/
  <GameTitle>.exe          # Renamed MuteEngine.Player runtime template
  game.mpak                # Obfuscated random-access .mpak v2 archive
  release.mute.json        # Minimal launch manifest (title, archive path, obfuscation key)
  ...runtime DLLs...
```

- **Studio "Test Packed Build":** Packs `game.mpak` into a temporary build folder and cold-boots `MuteEngine.Player` from `entryScript` / `entryStoryline` outside Studio's cursor-line state so `.muteignore` and asset issues are caught immediately.
- **Save & Persistent Locality:** Per-game saves and `persistent.json` live under `%AppData%\Mute Note Studios\Mute Player\<SafeGameId>\` (with optional portable `./saves/` mode if a portable marker or flag is present).

---

## 3. `.mpak` v2 Random-Access VFS (Slice 1)

- **Archive Format (`MPAK200\0`, backward-compatible reader for `MPAK100\0`):**
  - Header stores magic (`MPAK200\0`), entry count, and an index table containing `(RelativePath, Offset, CompressedLength, OriginalLength)`—completing `MutePackedEntryHeader.Offset`.
  - Random-access `MuteArchiveReader : IDisposable` reads only the index table on open and seeks/decompresses/unscrambles individual entries on demand (`OpenEntryStream` / `ReadEntryBytes`), avoiding eager full-archive RAM inflation.
- **Unified Virtual Asset Provider (`IMuteAssetProvider`):**
  - `DiskMuteAssetProvider` (Studio hot-reload workflow with filesystem `LastWriteUtc`) and `MpakMuteAssetProvider` (Standalone Player reading lazily from `MuteArchiveReader`).
  - `MuteProject` and `MuteProjectScriptIndex` can load cleanly from either disk or an `IMuteAssetProvider`.
  - `MuteImageDecoder` gains `TryDecodeImage(Stream, out MuteDecodedImage)` (and `ReadOnlySpan<byte>`/`byte[]` convenience) so `MuteRendererTextureCache<THandle>` decodes `.mpak` images without touching disk.
  - `MuteAudioService` supports loading audio through `IMuteAssetProvider` (via BRUTAL `SdlMixer` memory-IO if exposed by the binding, or a clean scoped cache/bridge managed and disposed by the service).

---

## 4. Rollback, Save/Load, Auto/Skip & Persistent Store (Slice 2)

- **Unified Beat Snapshot (`MutePlayerSnapshot`):**
  - Captures `(ScriptRelativePath, StorylineName, BeatOrdinalInStoryline, ProgramCounter, MuteStageState, Variables, HistoryCount, ScriptContentHash)`.
- **Ren'Py-Style Rollback:**
  - Bounded ring buffer (e.g., 128 beats) inside `MuteLivePlayer` recording a snapshot at every playable beat boundary (including before `input_choice` / `input_text`).
  - `Scroll Up` / `PageUp` rolls back state (sprites, BG, BGM, dialogue, variables, choices); `Scroll Down` rolls forward through rolled-back beats before advancing normally.
  - Dialogue **Backlog** lives cleanly on `H` and the HUD `Log` button (never conflicting with `Scroll Up`).
- **Save/Load Slots (Beat Snapshot + Decision Journal):**
  - Each save slot JSON stores a `MutePlayerSnapshot`, `History`, `SavedAtUtc`, scene caption/speaker summary, **and** an ordered `DecisionJournal` of `(StorylineName, TargetVar, ValueOrKey)` submissions.
  - **Load Fast Path:** If script content hash matches (or beat ordinal resolves cleanly inside the saved storyline), restore `MutePlayerSnapshot` in `<1ms`.
  - **Patch-Resilience Fallback:** If a post-release script edit shifted beats significantly, replay `DecisionJournal` deterministically up to the saved beat/checkpoint (falling back gracefully to storyline start with a non-crashing warning if an old choice key was deleted).
- **Auto-Read, Skip Seen Only & `persistent.json`:**
  - `persistent.json` tracks seen beat keys `(scriptRelPath, storylineName, beatOrdinal)` across runs and playthroughs.
  - `Hold Ctrl` / Skip toggle skips **seen beats only** by default (configurable via Preferences toggle *"Skip Unseen Text"*).
  - Auto-Read mode (`A`) advances automatically after typewriter completion + configurable delay.

---

## 5. Shared `MuteEngine.Runtime` & Native-Res `MuteEngine.Player` (Slice 3)

- **Project Split:** Extract shared rendering (`IMuteRenderer`, `VulkanMuteRenderer`, `OpenGlMuteRenderer`, `MuteImGuiRenderHost`, `MuteRendererTextureCache`, `MuteImageDecoder`), audio (`MuteAudioService`), and stage presentation (`StagePreviewPanel` presentation core + `StageBacklogOverlay`) into `src/MuteEngine.Runtime/`, referenced by both `MuteEngine.Studio` and `src/MuteEngine.Player/`.
- **Native Display Resolution Rendering:** Standalone Player renders stage backgrounds, sprites, and UI at **native window/display resolution** (using `baseWidth x baseHeight` strictly as the aspect ratio & virtual UI coordinate reference—never downscaling sharp art to `480p` in fullscreen).
- **Built-In VN Chrome + Drop-In Artist Skinning:**
  - Screens: Title Screen (`Start`, `Continue`, `Load`, `Preferences`, `Credits`, `Quit`), in-game compact quick HUD (`Back`, `Log`, `Auto`, `Skip`, `Save`, `Q.Save`, `Q.Load`, `Prefs`), `Esc` / Right-Click Pause Drawer, Save/Load Grid, Preferences (Master/BGM/SFX volumes, Text Speed, Auto Delay, Skip Unseen, Fullscreen/Windowed), and Choice Input Grace Lock (`~250ms` keyboard-only guard preventing accidental `Space` mis-commits).
  - **Drop-In Overrides:** Optional `assets/ui/` images (`textbox.webp`, `namebox.webp`, `choice_idle.webp`, `choice_hover.webp`, `title_bg.webp`) and `assets/fonts/` (`.ttf`/`.otf`) + optional `player` theme block in `project.mute.json` (accent colors, title bg/bgm, window icon). Missing overrides fall back cleanly to built-in crisp vector defaults.
  - **End of Script (`return` / EOF):** Cleanly returns to the Title Screen (unless preceded by a `credits "..."` call).

---

## 6. Declarative `.mcredits` & Studio Release Export (Slice 4)

- **`.mcredits` Format:** Lean, line-based declarative scrolling credits (NOT a duplicate branching programming language):
  - Directives: `*bg.<name> bgm.<name> speed.<px_per_sec>*`, `*image.<name>*`
  - Entries: `# Section Heading`, `Role: Name`, plain text with rich-text tags (`[b]`, `[i]`, `[color=...]`), and blank spacers.
  - Invoked from `.mscript` via `credits "ending"` (resolving `scripts/ending.mcredits` or matching non-ignored `.mcredits` file); skippable with click/`Esc`, then returns smoothly to Title Screen.
- **Studio Export Workflow:** Upgrades `File > Pack Obfuscated Release (.mpak)` into a clean **Export Release Bundle** modal supporting both raw `.mpak` packing and full Release Bundle export + 1-click **"Test Packed Build"**.
