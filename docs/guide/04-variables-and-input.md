# Variables & Input

Store local or project-wide `global` state, prompt for player text (`input_text`) or branching choices (`input_choice`), and interpolate into dialogue.

## Local vs Global Declarations
```mscript
// Shared across every non-ignored .mscript file in the project:
global char user = "Anon"
global char unknown = "???"
global char mute = "Mute"
global trust = 0

// Local to the current .mscript file only:
char stranger = "Stranger"
score = 0
```

## Player Text Input (`input_text`)
```mscript
unknown "\"What's your name?\""
input_text user
unknown "Nice to meet you, {user}."
```
- `input_text <char_id>`: updates both variable `<char_id>` and that character's nameplate; blank submission keeps the declared default (`"Anon"`).
- `input_text <temp_var>`: prompts into a variable (`""` if left blank, max `24` chars).

## Player Choices (`input_choice`)
```mscript
input_choice escape [
	"hallway": "Head down the hallway.",
	"stairs": "Head upstairs.",
	"vent": "Use the maintenance key." if has_key
]
```
- Stores the chosen option's **key** (`"hallway"`, `"stairs"`, `"vent"`) in `escape` while displaying the right-hand label (`{var}` interpolation supported).
- Optional `if <condition>` guards hide unavailable choices at runtime and dim them with `[if false]` in **Code Inspect**.

## Built-In Functions
| Function | Result |
| :--- | :--- |
| `normalized(x)` | Trim + collapse spaces + lowercase (`"  Eggy "` -> `"eggy"`) |
| `lowercase(x)` | Lowercase string |
| `uppercase(x)` | Uppercase string |
| `trim(x)` | Trim leading/trailing whitespace |
| `length(x)` | Character length as a number |
