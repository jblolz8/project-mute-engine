# Project Mute Engine — Roadmap & Core Invariants

## Core Load-Bearing Invariants (Non-Negotiable)

1. **Dual Vulkan 1.3 + OpenGL 4.1 Core Fallback:** Vulkan 1.3 is primary; OpenGL 4.1 Core fallback must stay first-class and verified by `run-tests.ps1`.
2. **Built-In Art Studio + Third-Party Source Workflow:** Native `.mart` layered editing, tablet input, expressive procedural brush model, and non-destructive `.muteignore` compatibility with Krita (`.kra`), Photoshop (`.psd`), Clip Studio Paint (`.clip`), etc.
3. **Single-Window Studio & Headless Core:** Instant Code Inspect cursor scrubbing, Play Live preview, `.mpak` archiving, and pure-managed GPU-free `MuteEngine.Core` testability.
4. **Pure-Managed Cross-Platform Image Pipeline:** Standardize on `SixLabors.ImageSharp` (`.webp`, `.png`, `.apng`, `.gif`, `.jpg`, `.bmp`, `.tga`) with zero platform-locked native image DLLs.

---

## Shipped Baseline

- **`.mscript` Language & Evaluator:** Lexer, parser, cross-file project index, path-sensitive linter, formatter, autocomplete, rich text (`[b]/[i]/[u]/[s]/[color]/[wave]/[shake]`), `storyline`/`jump`/`return`, `if`/`else if`/`else`, `switch`/`case`, `while`, `input_text`, `input_choice`, and `MuteLivePlayer`.
- **Single-Window Studio:** `Story Writing`, `Play Preview`, and `Art Studio` workspace tabs; Project Directory with `.muteignore` dimming & drag-drop; File Inspector with waveform & safe-zone guides; `F1` Studio Guide; `.mpak` archive packer; single-schema `%AppData%` settings & per-project session persistence.
- **Built-In Art Studio:** `.mart` binary layer format, blend modes, alpha-inheritance clipping masks, 22-parameter procedural brush engine, Windows Ink / WinTab stylus input, selection/transform/crop, and automatic lossless `.webp`/`.png` companion export.
- **Sample Showcase (`samples/MuteSampleProject`):** Lean `.webp`-based multi-story feature showcase hub (`introduction`, `story_test_list`, `stories/spooky_story`) + `CREDITS.md`.
- **Dual-Backend Shared Host & Verification:** Unified `MuteImGuiRenderHost` + `MuteRendererTextureCache<THandle>` across Vulkan 1.3 and OpenGL 4.1 Core (zero cross-backend coupling, frame-deferred Vulkan retirement, 178 headless xUnit tests + automated Vulkan & OpenGL GPU/audio stress bots).

---

## Parked Post-Commit #1 Engineering Refactors

- **Duplicate Asset-Key Linter Warning:** Emit a friendly diagnostic when two non-ignored assets in the same category (`bg/`, `bgm/`, `sfx/`, or `sprites/<char>/`) share the same filename stem across different subfolders.

---

## Planned Milestones

1. **Standalone `.mpak` Game Player & Release Distribution** *(Spec: [docs/architecture/standalone-player.md](architecture/standalone-player.md), Terms: [docs/GLOSSARY.md](GLOSSARY.md))*:
   - [x] **Slice 1 — `.mpak` v2 Random-Access VFS & Stream Loaders:** Offset-indexed `MPAK200` reader (backward-compatible with `MPAK100`), `IMuteAssetProvider` (Disk vs. `.mpak`), `MuteImageDecoder` stream decoding, and `MuteAudioService` VFS bridge (SDL3_mixer native memory-IO, zero temp files).
   - [x] **Slice 2 — Headless Rollback, Save/Load & `persistent.json`:** `MuteLivePlayer` Rollback ring buffer (`Scroll Up` / `PageUp`), unified Beat Snapshot + Decision-Journal Save/Load, Auto-Read (`A`), Skip-Seen-Only default, and per-game `persistent.json`.
   - [x] **Slice 3 — Shared `MuteEngine.Runtime` & Native-Res `MuteEngine.Player`:** Extract shared runtime from Studio; build `MuteEngine.Player` rendering at native display resolution with Title Screen, quick HUD + `Esc` drawer, Save/Load grid, Preferences, Rollback, Backlog (`H`), and `assets/ui/` + `assets/fonts/` drop-in artist skinning.
   - [ ] **Slice 4 — Declarative `.mcredits` & Studio 1-Click Release Export:** Scrolling `.mcredits` format + `.mscript` `credits "..."` verb + Studio Release Bundle export (`<GameTitle>.exe` + `game.mpak` + `release.mute.json`) and 1-click *"Test Packed Build"*.
2. **External Brush Importers for Art Studio:**
   - **Krita `.bundle` import** (`.kpp` presets + tip/grain assets mapped onto `MuteBrushPreset` & custom tip masks).
   - **ibisPaint & Clip Studio Paint brush QR code import** mapped into the same internal brush engine.
3. **Art Studio Guide & Ergonomics Polish:**
   - Add `docs/guide/09-art-studio.md` covering layers, clipping masks, companion exports, and brush tuning.
   - Explore multi-expression / variant export workflows so character sprite variations don't require duplicating full canvases.
4. **Expanded VN Authoring & Staging Tools:**
   - Storyline / branching graph overview, richer stage camera & motion choreography, and audio/voice-over tooling as real story needs emerge.
