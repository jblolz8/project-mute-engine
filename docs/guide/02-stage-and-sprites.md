# Stage & Sprites

Directives live inside `*...*` (space-separated, never commas).

## Backgrounds & Transitions
| Directive | Effect |
| :--- | :--- |
| `bg.<name>` | Switch background (`assets/bg/<name>.*`) |
| `bg.none` | Clear background to black |
| `transition.dissolve` | Cross-dissolve (`fade`, `wipe`, `instant` also supported) |
| `transition.shake` | Camera shake (`hpunch`, `vpunch` also supported) |

```mscript
*bg.classroom transition.dissolve* "Morning arrives."
```

## Character Sprites
| Directive | Effect |
| :--- | :--- |
| `show.<char>` | Show character sprite (defaults to `center`) |
| `expression.<expr>` | Set sprite image (`assets/sprites/<char>/<expr>.*`) |
| `position.<slot>` | `far_left`, `left`, `center`, `right`, `far_right`, `offscreen` |
| `hide` / `hide.<char>` | Hide active speaker or specific character |
| `hide.<slot>` / `hide.all` | Hide slot occupant or all sprites |

```mscript
*show.mute expression.mute_smile position.center*
mute "Ready to begin?"
```

## Sprite Sizing, Animated Formats & Safe Zones
- Supported static & looping animated image formats: `.png` (including animated APNG), `.apng`, `.gif`, `.webp` (static & animated), `.jpg` / `.jpeg`, `.bmp`, and `.tga`.
- Animated `.gif`, `.apng` / animated `.png`, and animated `.webp` expressions and backgrounds loop automatically using each frame's embedded timing.
- Sprites always scale to **100% stage height** (`bottom`-aligned) while preserving their native aspect ratio.
- Toggle **Guides** in the **File Inspector** when viewing any sprite or background to preview the `16:9` frame and dialogue box occlusion line (`~74.6%` height).
