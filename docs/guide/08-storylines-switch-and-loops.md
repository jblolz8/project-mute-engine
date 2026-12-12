# Storylines, Switch & Loops

Organize scenes into named `storyline` blocks, route across `.mscript` files with `jump`, match choices with `switch`, and repeat logic with `while`.

## Storylines & Cross-Script `jump`
```mscript
storyline "intro" {
	mina "Which way do we run?"
	input_choice escape [
		"hallway": "Head down the hallway.",
		"stairs": "Head upstairs."
	]
	switch escape {
		case "hallway": jump "hallway_run"
		case "stairs": jump "stairs_death"
		default: jump "secret_ending"
	}
}

storyline "hallway_run" {
	*bg.corridor transition.fade*
	"You sprint down the dim corridor!"
	return
}
```
- `storyline "name" { ... }` blocks are top-level only (non-nestable) and **never fall through** into subsequent storylines when reaching `}`.
- `jump "name"` transfers execution to `storyline "name"` in the same file or any non-ignored `.mscript` file in the project.
- `return` exits the current storyline immediately.

## `switch / case / default`
- Supports single-line `case "a", "b": <statement>` (including directive beats like `case "a": *bg.hall* "Run!"`) or multi-line indented statement lists.
- Cases **auto-break** with zero C-style fallthrough.

## `while` Loops (`break` / `continue`)
```mscript
attempts = 0
while attempts less_than 3 {
	attempts += 1
	if attempts equals 2 {
		continue
	}
	if ready {
		break
	}
}
```
- `while <condition> { ... }` is capped at `64` iterations in **Code Inspect** and `8,192` op steps in **Play Live** to keep Studio responsive.
