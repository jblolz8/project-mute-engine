# Dialogue & Flow

Quick reference for speakers, narration, inline pacing tags, and hiding the dialogue box.

## Characters & Dialogue
```mscript
char mute = "Mute"
char unknown = "???"

// Narration (no nameplate)
"Cool air drifts across the classroom."

// Named speaker + indented continuation
mute "First sentence."
	"Indented line keeps the active speaker."

// Multiple beats on one line (appends to current box)
"First part." "Second part after click."
```

## Clearing / Hiding the Dialogue Box
Use `clear` either outside `*...*` or inside `*...*` to hide both the dialogue box and speaker nameplate:
```mscript
*bg.shock_cg pause.1.0* clear
*bg.heart_cg wait* clear
*clear*
clear
```
- `*clear.all*` clears the dialogue box/nameplate **and** hides all visible sprites.

## Inline Tags & Interpolation
| Syntax | Behavior |
| :--- | :--- |
| `{var}` | Inserts current value of variable or `char` display name |
| `\{` / `\}` | Literal `{` or `}` inside dialogue |
| `\[` / `\]` | Literal `[` or `]` inside dialogue |
| `\"` | Literal `"` inside dialogue |
| `/p` | Pause `0.35s` mid-sentence |
| `/p=500` | Pause `500ms` (`0.5s`) mid-sentence |
| `/s` | Wait for player click mid-sentence before continuing |

## Rich Text Styling & Animated Effects
Dialogue strings and `input_choice` option labels support unified bracket tags (nestable in any combination):
| Tag | Behavior |
| :--- | :--- |
| `[b]...[/b]` | **Bold** text (`Ctrl+B` or Right-Click) |
| `[i]...[/i]` | *Italic* text (`Ctrl+I` or Right-Click) |
| `[u]...[/u]` | Underlined text (`Ctrl+U` or Right-Click) |
| `[s]...[/s]` | Strikethrough text (`Ctrl+Shift+S` or Right-Click) |
| `[color=#RRGGBB]...[/color]` | Custom hex (`#RRGGBB` / `#RRGGBBAA`) or named color (`red`, `gold`, `cyan`, `green`, `yellow`, `orange`, `purple`, `pink`, `white`, `gray`) — click the inline swatch in the Script Editor to open a live color picker |
| `[wave]...[/wave]` | Smooth vertical sine-wave per-glyph animation (`1.0` default intensity; tweak with `[wave=0.2]` to `[wave=10.0]`) |
| `[shake]...[/shake]` | Jittery per-glyph shake animation (`1.0` default intensity; tweak with `[shake=0.2]` to `[shake=10.0]`) |
| `[/]` | Reset all active rich text styles and colors |

## Box Limits
- Formalized **3-row** dialogue box (`180` visible characters recommended max per box; rich text tags do not count toward character limits or typewriter time).
