# Project Mute Engine (`project-mute-engine`)

An in-house Visual Novel Engine & Single-Window Studio built on the **BRUTAL Framework** (`.NET 10`, Dual **Vulkan 1.3 / OpenGL 4.1 Core** Renderer, **Dear ImGui**, **SDL3_mixer**, **SixLabors.ImageSharp**, and built-in **.NET ZLib**).

## Key Features

- **Custom `.mscript` Story DSL**:
  - Local and project-wide `global` character & variable declarations (`char mute = "Mute"`, `global char unknown = "???"`, `=`, `+=`, `-=`), plus `{var}` interpolation in dialogue, choice labels, and speaker nameplates.
  - Structured flow control: cross-script `storyline "..." { ... }` + `jump "..."` / `return`, `if ... { } else if ... { } else { }`, `switch / case / default`, and `while` loops (`break` / `continue`) with dual word & symbol operators (`equals` / `==`, `not_equals` / `!=`, `greater_than` / `>`, `less_than` / `<`, `greater_or_equal` / `>=`, `less_or_equal` / `<=`, `match_in`, `not_match_in`, `and` / `&&`, `or` / `||`, `not` / `!`) and string helpers (`normalized`, `lowercase`, `uppercase`, `trim`, `length`).
  - Interactive player prompts: `input_text` (live stage text box) and guarded `input_choice` cards (`"key": "Label" if <cond>`), with non-blocking **Code Inspect** previews.
  - Inline pacing & rich text: `/p`, `/p=500`, `/s` click-stops, `*pause.1.5*` / `*wait*` holds, `[b]` / `[i]` / `[u]` / `[s]` / `[color=...]` / `[wave]` / `[shake]` tags, and inline stage directives (`*bg.classroom transition.dissolve bgm.track*`, `*show.mute expression.smile position.center*`, `*hide.mute sfx.scribble*`).
- **Single-Window Studio (`Story Writing`, `Play Preview`, `Art Studio`)**:
  - **Script Editor & Diagnostics**: Scrollable `.mscript` / `project.mute.json` / `.muteignore` tabs, syntax & rich-text highlighting, inline color swatches, autocomplete, formatter (`Shift+Alt+F`), `Ctrl+Click` storyline navigation, and cross-file path-sensitive linting.
  - **Stage Preview & File Inspector**: Instant branch-aware **Code Inspect** cursor scrubbing, interactive **Play Live** (looping BGM, animated `.gif`/`.apng`/`.webp` sprites, Dialogue Backlog `H`, `Ctrl` fast-forward skip), **OS Borderless Fullscreen**, audio waveform auditioning, and `16:9` / dialogue-occlusion guides.
  - **Built-In Art Studio (`.mart`)**: Layered raster canvas with groups, blend modes, alpha-inheritance clipping masks, procedural brushes (with pressure size/opacity, grain, bristle/chalk tips, scatter, jitter), Windows Ink / WinTab tablet input, Krita-style canvas gestures, selection/transform/crop tools, and automatic companion `.webp` / `.png` export on save.
  - **Project Pipeline & `.muteignore`**: Recursive asset discovery (`scripts/`, `assets/{bg,sprites,bgm,sfx}`), `.gitignore`-style `.muteignore` rules keeping third-party source files (`.kra`, `.psd`, `.clip`, `.mart`, etc.) dimmed in Project Directory and excluded from linting and `.mpak` release archives.
  - **In-Studio Guide (`F1`)**: Searchable, pinnable reference powered by `docs/guide/`.
- **Dual Renderer & Headless Core**:
  - Uses **Vulkan 1.3** by default and automatically falls back to **OpenGL 4.1 Core** (or when launched with `--opengl`).
  - `MuteEngine.Core` is completely headless and GPU-free, backed by an automated xUnit regression suite.

## Running & Testing

```powershell
# Launch Mute Studio (opens last active project, defaulting to samples/MuteSampleProject)
dotnet run --project src/MuteEngine.Studio/MuteEngine.Studio.csproj

# Launch explicitly with OpenGL 4.1 Core backend
dotnet run --project src/MuteEngine.Studio/MuteEngine.Studio.csproj -- --opengl

# Run full build + xUnit tests + Vulkan & OpenGL GPU stress bots
.\run-tests.ps1

# Run build + headless xUnit tests only
.\run-tests.ps1 -SkipGpuStress
```

User preferences, custom brush presets, and per-project session state are stored in `%AppData%\Mute Note Studios\Mute Engine\user-settings.json` (never inside the repository).
