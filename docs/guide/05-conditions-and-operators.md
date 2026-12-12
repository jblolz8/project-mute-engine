# Conditions (if / else)

Branch story beats with `if`, `else if`, `else`, and nested `{ ... }` blocks (`elif` is not used).

## Branch Syntax
```mscript
if normalized(user) match_in ("egg", "eggy", "omelettepony") {
	*bg.shock pause.1.0* clear
	"Secret reaction!"
} else if length(user) equals 0 {
	"Staying mysterious?"
} else {
	"Nice to meet you, {user}."
}
```

## Condition Operators (Word & Symbol)
| Word Keyword | Symbol | Example |
| :--- | :--- | :--- |
| `equals` | `==` | `score equals 10` / `score == 10` |
| `not_equals` | `!=` | `user not_equals "Anon"` |
| `greater_than` | `>` | `score greater_than 5` |
| `less_than` | `<` | `score less_than 5` |
| `greater_or_equal` | `>=` | `score >= 10` |
| `less_or_equal` | `<=` | `score <= 10` |
| `match_in` | — | `x match_in ("a", "b", "c")` |
| `not_match_in` | — | `x not_match_in ("a", "b")` |
| `and` / `or` / `not` | `&&` / `\|\|` / `!` | `ready and not failed` |

## Code Inspect Scrubbing
- Placing the editor cursor inside any `if` / `else if` / `else` block previews that branch directly on the Stage Preview!
