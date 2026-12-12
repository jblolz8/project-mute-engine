# Pending Human Decisions (`docs/PENDING_DECISIONS.md`)

**Next ID:** DEC-005

Open creative, art, UX, and product-direction items that autonomous runs must treat as Do-Not-Guess zones until decided by the human developer.

- **`DEC-001` `[ASSET]` — Optional Sample Drop-In UI Skin, Custom Font & Default Player Icon**
  - **Area / Seam:** `samples/MuteSampleProject/assets/ui/`, `samples/MuteSampleProject/assets/fonts/`, `src/MuteEngine.Player/`
  - **What's Ready:** Full `assets/ui/` + `assets/fonts/` VFS discovery, `MuteStageSkin` resolution, custom TTF/OTF ImGui loading, and built-in vector/system-font fallbacks are implemented and tested across Disk and `.mpak`.
  - **Human Action Needed:** Decide whether to author sample drop-in UI art (`textbox.webp`, `namebox.webp`, `choice_idle.webp`, `choice_hover.webp`, `title_bg.webp`), a custom `.ttf`/`.otf` font for `MuteSampleProject`, and/or a default standalone player icon for unskinned releases.

- **`DEC-002` `[FEEL/UX]` — Standalone Player Built-In Chrome Polish & Font Hierarchy**
  - **Area / Seam:** `src/MuteEngine.Player/MutePlayerApp.cs` (Title Screen, bottom-right 8-button Quick HUD, Pause Drawer, 2×4 Save/Load Grid, Preferences Overlay, Toasts)
  - **What's Ready:** Full interactive Ren'Py-style screen/overlay state machine, native-resolution aspect fitting, zero click-bleed HUD gating, `250ms` choice grace lock, overwrite confirmation, and toast notifications are implemented and tested on Vulkan 1.3 and OpenGL 4.1 Core.
  - **Human Action Needed:** Playtest `MuteEngine.Player.exe` live and tune visual spacing, HUD placement/opacity, menu typography (whether menus/HUD adopt the game's custom `dialogueFont` or stay dedicated), and default Master Volume / Text Speed feel.

- **`DEC-003` `[DIRECTION]` — Single Master Volume vs. Separate Master / BGM / SFX Volume Buses**
  - **Area / Seam:** `src/MuteEngine.Runtime/Audio/MuteAudioService.cs`, `src/MuteEngine.Player/MutePlayerPreferences.cs`
  - **What's Ready:** Master Volume slider + mute persistence in `player-prefs.json` and `MuteAudioService.Volume` mixer gain are wired and tested; `MuteAudioService` already keeps separate `_bgmTrack` and `_sfxTrack` tracks.
  - **Human Action Needed:** Confirm whether Preferences should stay a single Master Volume slider or expand `MuteAudioService` + `player-prefs.json` to independent Master / BGM / SFX sliders.

- **`DEC-004` `[FEEL/UX]` — Sample `.mcredits` Content & Scrolling Credits Visual Pacing**
  - **Area / Seam:** `samples/MuteSampleProject/scripts/`, `src/MuteEngine.Runtime/Stage/MuteCreditsOverlay.cs`
  - **What's Ready:** Declarative `.mcredits` parser, `.mscript` `credits "..."` verb, `MuteCreditsOverlay` (bg, BGM, headings, `Role: Name` split columns, rich text, inline images, `3x` fast-forward, click/`Esc` skip), Player Title Screen `Credits` button, and Studio Play Live preview are implemented and tested.
  - **Human Action Needed:** Decide whether to author a sample `scripts/credits.mcredits` for `MuteSampleProject` (activating the Title Screen `Credits` button) and playtest `MuteCreditsOverlay` scroll speed, heading/role column spacing, and inline image sizing.
