# Timing & Audio

Control beat pacing, click-waits, looping BGM, and one-shot sound effects.

## Stage Timing
| Directive | Effect |
| :--- | :--- |
| `pause.<sec>` | Hold stage for `<sec>` seconds before continuing (`pause.1.0`) |
| `wait` | Wait for player click on a stage-only beat |

```mscript
*bg.mute_showing_sticky_note_at_you_shock pause.1.0* clear
*bg.mute_hi_mom_heart wait* clear
```

## Background Music & SFX
| Directive | Effect |
| :--- | :--- |
| `bgm.<name>` | Play & loop `assets/bgm/<name>.*` seamlessly |
| `bgm.stop` | Stop active background music |
| `sfx.<name>` | Trigger one-shot `assets/sfx/<name>.*` |

```mscript
*bgm.classroom_theme* "Class starts."
*sfx.scribble* "She writes a quick note."
*bgm.stop* "Silence."
```

## Audio Preview Tips
- Select an audio file in **Project Directory** (`Space` to play/pause) or use the **File Inspector** waveform scrubber and **Loop** toggle.
- Supported formats: `.ogg`, `.flac`, `.wav`, `.mp3`.
