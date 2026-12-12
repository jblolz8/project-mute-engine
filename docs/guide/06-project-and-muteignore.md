# Project & .muteignore

Folder conventions, `project.mute.json` settings, ignoring source files, and `.mpak` release builds.

## Standard Folders
| Path | Usage |
| :--- | :--- |
| `scripts/` | `.mscript` story files (`entryScript` & optional `entryStoryline` in `project.mute.json`) |
| `assets/bg/` | Background & CG images (`.webp`, `.png`, `.jpg`, `.gif`, `.apng`) |
| `assets/sprites/<char>/` | Character expression images (`mute_smile.png`) |
| `assets/bgm/` | Looping music tracks |
| `assets/sfx/` | One-shot sound effects |

## Asset Naming Rule
- Use lowercase `snake_case` (`classroom_night.webp`, `mute_smile.png`) and avoid reserved keywords (`clear`, `wait`, `if`, `input_text`, `storyline`, `jump`, etc.).

## Editing `project.mute.json` & `.muteignore`
Double-click either `project.mute.json` or `.muteignore` in **Project Directory** (or click **Open in Text Editor** in **File Inspector**) to edit them directly with live validation (`CFG001`–`CFG011`, `IGN001`–`IGN005`) and `Shift+Alt+F` formatting.

```gitignore
# Source art & work-in-progress files
*.kra
*.kra~
*.psd
*.xcf
build/
```
- Ignored files stay visible at **50% opacity** in **Project Directory**, are skipped by asset & script linting, and are excluded from **File > Pack Obfuscated Release (.mpak)**.
