# Project Mute Engine Glossary

Canonical domain terminology for authoring, staging, packaging, and playing visual novels in Project Mute Engine.

## Authoring & Scripting

**Beat**:
A single playable progression unit in an `.mscript` file—such as a dialogue line, inline `/s` segment, player prompt, or stage-only hold (`*pause*` / `*wait*`).
_Avoid_: Line, Step, Frame

**Storyline**:
A named, non-nestable top-level narrative block (`storyline "name" { ... }`) targeted by `jump "..."` across any non-ignored `.mscript` file in a project; reaching `}` exits rather than falling through.
_Avoid_: Label, Scene, Chapter

**Code Inspect**:
Studio's instant, non-blocking live preview mode that evaluates and displays the exact stage state at the editor's current cursor position.
_Avoid_: Live Scrub, Preview Mode

**Play Live**:
Interactive, real-time story execution driven by `MuteLivePlayer` with typewriter reveal, audio playback, input prompts, choices, and transitions.
_Avoid_: Run Mode, Game Loop

**`global` Variable**:
A project-wide story variable or character declared with `global` whose value spans `.mscript` files within a single playthrough and resets per save slot.
_Avoid_: Persistent Variable, Session Variable

**`persistent` State**:
Cross-playthrough player data stored outside individual save slots—such as seen-beat tracking for Skip Seen Only and future gallery or ending unlocks.
_Avoid_: Global Variable, User Settings

**`.mcredits`**:
A lean, declarative scrolling-credits script invoked from `.mscript` after a story ending before returning to the Title Screen.
_Avoid_: Credits Script, Ending Storyline

## Playback & Player Experience

**Rollback**:
Live state reversal (`Scroll Up` / `PageUp`) that steps backward through recent played beats, restoring prior sprites, backgrounds, audio, variables, and choice prompts.
_Avoid_: Undo, Rewind, Backlog

**Backlog**:
The read-only scrollable transcript (`H` / HUD `Log`) of dialogue, choices, and text inputs already encountered in the active playthrough.
_Avoid_: Rollback, Chat Log

**Beat Snapshot**:
A serializable capture of active playback state at a beat boundary (storyline, beat ordinal, stage state, variables, and history length) powering both Rollback and Save/Load.
_Avoid_: Save Blob, VM Dump

**Decision Journal**:
The ordered log of player choice keys and text-input submissions recorded alongside a Beat Snapshot so saves can recover gracefully across post-release script edits.
_Avoid_: Replay Log, Input Tape

## Assets & Packaging

**`.mart` & Companion Export**:
Art Studio's layered source format (`.mart`, ignored by `.muteignore`) paired with an auto-exported runtime image (`.webp` or `.png`) consumed by the stage and `.mpak` packer.
_Avoid_: Source PNG, Flattened Art

**Drop-In UI Skin**:
Optional artist-painted UI images (`assets/ui/`) and fonts (`assets/fonts/`) that override the Standalone Player's built-in vector chrome without writing UI code.
_Avoid_: Custom Screen Script, GUI Code

**`.mpak` Archive**:
The obfuscated, compressed, random-access game package containing a project's non-ignored runtime scripts and assets for Standalone Player execution.
_Avoid_: Bundle, Pak File

**Release Bundle**:
A self-contained playable distribution folder exported from Studio containing the renamed Standalone Player binary (`<GameTitle>.exe`), `game.mpak`, and its release manifest/key.
_Avoid_: Cartridge, Installer
