# Talemark operator registry

Talemark is the language inside `.tale` files. This is the authoritative list of its markers and
operators. See the [syntax reference](talemark-syntax.md) for complete stories, the [glossary](glossary.md) for
terms, and the
[syntax principles](../developer/language-changes.md#syntax-principles) and
[language-change checklist](../developer/language-changes.md) before proposing new syntax.

Everything on this page describes what the compiler accepts today. Changes that are planned but not
built yet are listed separately under [planned changes](#planned-changes).

## Names and values

Story identifiers start with an ASCII letter (`A`-`Z`, `a`-`z`) or `_`. The remaining characters are
ASCII letters, digits or `_`, with optional single `.` or `-` separators between groups.
Separators cannot be adjacent or end a name. Names are case-sensitive.
Lowercase kebab-case is a style recommendation, not a parser restriction. The scene/story
naming lint rules TWL001 and TWL002 check that style only when a story enables them.

- Valid: `weapon.knife`, `camp.arrival`, `_guide`, `north-gate`, `act.2`.
- Invalid: `2doors`, `camp..arrival`, `north.-gate`, `door-`, `café`.
- `weapon.knife` is one name, not a read of `knife` on `weapon`.
- Use `:` for access: `faction:explorers-guild:standing`, `player:hp`.
- Use spaces around subtraction: `var:coins - 1`. `var:coins-1` reads the name `coins-1`.
  A minus at the start of a numeric operand means negation: `-3`.

The same story-name character set applies in the compiler, manifest schema and editor grammar.
Expression words such as `true`, `false`, `and`, `or`, `not`, `has` and `visited` have special meanings
in their expression positions; a valid spelling is not a guarantee that a name is available there.
`first-visit` is special only directly after the subject of `player first-visit <scene>`, so it
remains available as a name elsewhere.
Named predicates use these same case-sensitive identifier rules, including dotted and hyphenated
names such as `@Can.Open-door`. Invalid predicate names are rejected at C# registration.
Manipulator names depend on their registration contract.
Pronoun properties use `character:pronoun:subject`, `:object`, `:reflexive`,
`:possessive-pronoun:determiner` and `:possessive-pronoun:independent`.
`character:pronoun` is subject shorthand. Dots remain part of names, not property access.

### Reader text, quotes and escapes

Reader-facing text inside syntax uses double quotes.
Names remain bare. `"Joel's cat"` is text; `weapon.knife` is a name. Single quotes are not a second
Talemark string delimiter: apostrophes are ordinary text.

Inside double-quoted strings, `\"` means a literal double quote and `\\` means a literal
backslash. Image paths accept only those two escapes and remain literal.
Expression strings and `#one-many`
arguments accept plain-text `{expression[#manipulators]}` substitutions and also use `\{`
and `\}` for literal braces. Quotes inside substitutions do not need escaping. Formatting
manipulators and images are not allowed in these strings. `{fragment id}` inserts a plain-text
fragment.
In reader text, a backslash before any ASCII punctuation or symbol quotes that character, so
`\{` and `\}` show literal braces; a backslash before letters, digits, whitespace or non-ASCII
characters remains visible. Image alt text uses this reader-text rule.

Write `"C:\\stories"` for the text `C:\stories`: a literal backslash inside a Talemark string
is always doubled. Malformed expression strings report TW1001; manipulator arguments report TW2006. An unclosed
enclosing brace can additionally produce TW1004. Scene titles, dialogue and choice labels are not
quoted: `@title The door`, `> guide: Hello.`, `* [Open the door] -> hall`. Quotes added to those
forms are shown to the reader as part of the text.
Image calls use `{image("path", "alt text")}`. The path is a literal string. Alt text uses the
same reader-text grammar as prose. Both arguments decode `\"` and `\\`; other path escapes produce
TW1014, while unknown letter escapes in alt text remain literal. A nested `{image(...)}` in alt
text also produces TW1014. See the
[reader-text grammar](#reader-text-grammar).

The manifest is YAML, not Talemark: YAML quoting and escaping still apply there. A Talemark
expression stored in YAML must first survive YAML decoding.

## Construct families and argument slots

Every Talemark construct belongs to one family. The family decides where the construct can appear,
what it produces, and how it reads its arguments. New syntax must fit an existing family, or the
[language-change checklist](../developer/language-changes.md) proposal must explain why a new family
is needed.

| Family | Recognized by | Where | Produces | Examples |
|---|---|---|---|---|
| Line directive | The first characters of a trimmed line. One directive per line. | Scene bodies; metadata directly after `===`. | Story structure: a scene, metadata, choice, speech, effect batch, check block, divert or comment. | `=== camp`, `@title`, `* [Go] -> hall`, `> guide: Hi.`, `~ set flag:x`, `::: skill-check`, `-> hall`, `// note` |
| Reader text | The default content of a text unit. | Paragraphs, speech text, choice labels, image alt text. | Formatted text shown to the reader. | `**Danger** ahead` |
| Inline construct | `{` and its matching `}` inside reader text. | Any reader text. | Substituted text, a conditional branch, media, or inserted fragment text. | `{player:first-name}`, `{if flag:x}`, `{image("map")}`, `{fragment greeting}` |
| Expression | An expression slot. | Substitutions, `{if}`, `@requires`, `(requires ...)`, assignment values, quantities and check DCs. | A typed value: number, boolean, text or tier. Numeric postfix operations preserve the number type. Never changes state. | `player:hp > 0`, `player visited camp`, `(player:hp * 0.1)#round-up`, `0.6#round#one-many("point", "points")` |
| Text manipulator | `#name` after a substitution's value. | The end of a substitution only, after any numeric modifiers. | Text or formatted text. Applied left to right. Never changes state. | `#capitalize`, `#bold`, `#one-many("is", "are")` |
| Effect | A statement in a `~` line or a choice `{ ... }` block, separated by `;`. | Effect lines and choice effects. | A state change, with no value. | `set flag:x`, `give player rope 2`, `var:coins += 1` |
| Clause | A fixed word, or a word followed by `:`, attached to a directive. | Choices, checks and hub requirements. | Modifies its directive. | `(requires ..., shown "reader text")`, `success:`, `skill-check perception dc 12` |

### Argument slots

Every position that holds author input has exactly one slot kind. The slot kind, never the content,
decides how that input is read. Quotes only delimit an argument; they do not decide whether `*` or
`{` has meaning inside it. **If a slot accepts substitutions, it is reader text.** Plain-text
reader-text slots may restrict formatting, inline constructs and escapes.

| Slot kind | How it is read | Delimited by | Escapes | Current slots |
|---|---|---|---|---|
| Name | One bare identifier using the [shared name rules](#names-and-values). | The construct's punctuation or whitespace. | None. | Scene IDs, `{fragment id}`, `{partial id}`, `player visited <scene>`, effect targets, item and character IDs. |
| Tag | Nonempty text without commas, trimmed. Not a story name. | Commas, or the end of the line. | None. | `@tags`, `@fragment` and `@partial` values; `@hub` tags. |
| Integer literal | A whole number; each slot sets its own range. | End of line. | None. | `@priority` (any integer) and `@hub-limit` (positive). |
| Expression | The [expression grammar](#value-and-expression-operators) and binding order. | The construct: braces, parentheses or end of line. | Only inside its string literals. | `{if ...}`, substitutions, `@requires`, `(requires ...)`, assignment values. |
| Literal text | Exact text after decoding quote escapes. No substitutions or formatting. | Double quotes. | `\"` and `\\`; any other escape is an error. | Image paths. |
| Reader text | The [reader-text grammar](#reader-text-grammar): formatting and inline constructs. | A text-unit boundary, or double quotes when inside other syntax. | Reader-text escapes, plus `\"` when quoted. | Prose, speech text, choice labels, `@choice-label`, image alt text, and the optional text in a `shown` clause. Fragments insert at compile time. |
| Plain-text reader text | Text with substitutions and plain-text `{fragment id}` uses, but without formatting, images or conditional blocks. | Double quotes. | `\"`, `\\`, `\{` and `\}` only. | Expression strings and `#one-many` arguments. |
| Plain line text | The rest of the line, trimmed. No substitutions or formatting. | End of line. | None. | `@title`. |

Reader text that sits inside other syntax, such as a `shown` clause or image alt text, uses double
quotes. Speech and choice labels keep their unquoted forms.

### Callable construct contract

A *callable* is any named construct that takes arguments or works like a method: predicates,
text manipulators, the image constructor, `@hub` groups, effect commands and check clauses.
Each callable is documented in this registry with:

1. **Family and result**: which family it belongs to, and the value, text, media or state change
   it produces.
2. **Contexts**: where it is valid. Anything else is a diagnostic, never silent text.
3. **Name**: spelling and case sensitivity. Names follow the shared identifier rules unless a
   registration contract says otherwise.
4. **Arguments**: an ordered list of slots. For each, give its slot kind, whether it is required,
   its default, which values it accepts and who validates them. Accepted values belong to the
   callable, not to a global reserved-word list.
5. **Timing and mutation**: when it is evaluated. Expressions, predicates and manipulators never
   change state; only effects do.
6. **Composition**: chaining, nesting and precedence, or a note that it is structural.
7. **Diagnostics**: codes and source ranges for malformed, incomplete and obsolete forms,
   including partial input while typing.
8. **Editor surface**: completion, hover and highlighting for its name and finite arguments.

**Shape guideline for new callables.** Expression-family callables (predicates, manipulators and
constructors) use `name(arg, arg)`. Arguments are separated by commas. Text arguments are
double-quoted, and names are bare. Whitespace is allowed around `(`, `,` and `)`. A callable with
no arguments omits the parentheses, as in `#capitalize` or `@CanPickLock`. Effects are statements,
not calls: they keep the word-command shape `verb target [value]`. Clauses keep their label words.
New callables follow this guideline. Existing exceptions are listed below.

| Callable | Family and result | Arguments (slot kind) | Contexts | Notes |
|---|---|---|---|---|
| `player visited scene` | Expression predicate; boolean. | One scene name. | Expressions. | True when the player has entered the scene at least once. |
| `player first-visit scene` | Expression predicate; boolean. | One scene name. | Expressions. | Sugar for `<scene>:player:visits == 1`, lowered to the same bound expression: false before the first entry, true during the first visit, false on later visits. |
| `#round`, `#round-up`, `#round-down` | Numeric modifier; number. | None. | Numeric expression slots. | Round to nearest with midpoint ties away from zero, mathematical ceiling, or mathematical floor. Use exact values; chain left to right and parenthesize compound expressions. |
| `scene:player:visits`, `<scene>:player:visits` | Expression reference; number. | Owning-scene alias or one scene name. | Expressions. | Counts player entries, including repeated entries. In a scene, `scene` means the containing scene; in hub candidates and their labels/text it remains the candidate scene. Manifest triggers and character rules with no scene owner read the current scene. Other-character visit counts are unsupported. |
| `item:<id>:<property>` | Expression reference; the declared custom property's scalar type. | Item ID and custom property key. | Expressions and assignments. | Reads the current definition value. Engine item settings are not custom properties; `name` remains the display-name property. |
| `var:<id>:<key>` | Item-variable property reference; text for `name`, otherwise the declared scalar type. | Item variable ID and property key. | Expressions and assignments. | Reads or changes the item definition or the specific held group. A divisible held item uses its single tally. |
| `character:inventory:item`, `character:inventory:item:name` | Expression reference; text. | Character ID and item ID. | Expressions. | Reads the held display name, or the declared name when unheld. Divisible items have one tally; non-divisible items read the front group. Item grammar still comes from the item definition. |
| `character:inventory:item:count` | Expression reference; number. | Character ID and item ID. | Expressions. | Reads the held quantity, or 0 when not held; read-only, changed with `give` or `take`. |
| `character:inventory:item:<property>` | Expression reference; the declared custom property's scalar type. | Character ID, item ID and custom property key. | Expressions. | Reads the held value, or the current definition value when unheld. Divisible items read their single tally; non-divisible items read the front group. `count` and `name` are engine properties, not custom properties. |
| `character has item [quantity]` | Expression predicate; boolean. | Character name, item name or item variable, optional numeric expression. | Expressions. | Infix word, not a call. Without a quantity, true for any positive holding; with one, true when the held quantity is at least that amount. |
| `@Name` | Expression predicate; boolean. | None. | Expressions. | Registered by a C# story project. |
| `#capitalize`, `#upper`, `#lower`, `#a`, `#the`, `#this`, `#that`, `#possessive` | Text manipulator; text. | None. | End of a substitution. | Chain left to right before any formatting manipulator. |
| `#bold`, `#italic` | Text manipulator; formatted text with a `TextStyle`. | None. | End of a substitution. | Lowered to the same `StyledTemplate` model as prose formatting; can follow text manipulators and each other, but not be followed by text manipulators. |
| `#one-many("singular", "plural")` | Text manipulator; text. | Two quoted arguments, both required; arguments accept plain-text substitutions. | Number-valued expressions, pronoun and item-name references, including item variables. | Only multi-argument manipulator. |
| `image("path", "alt")` | Inline construct; media. | Literal-text path, required; reader-text alt, optional. | The whole content of a `{ }` in reader text. | Not an expression; no `#` chaining. |
| `tag and tag [and tag…]` | Hub intersection; all listed tags. | Two or more distinct tags. | `@hub` only. | Do not mix with `or`. |
| `tag or tag [or tag…]` | Hub union; at least one listed tag. | Two or more distinct tags. | `@hub` only. | Do not mix with `and`. |
| `set flag:id`, `clear flag:id` | Effect. | One flag reference. | Effects. | Word command. |
| `give`/`take character item [n]` | Effect. | Character name, item name, optional number expression (default 1). | Effects. | Space-separated arguments. |
| `skill-check [actor] skill [dc n][, hidden]` | Expression; number without `dc`, boolean with `dc`. | Optional character name, stat name, optional number expression and note-visibility modifier. | Conditions, requirements, numeric effects and trigger `do` effects; not trigger `when`. Also used by choice checks and `:::` blocks. | One result per authored occurrence and scene visit. `, hidden` suppresses its note only; replay recomputes the keyed result. |

Known inconsistencies (see [planned changes](#planned-changes)):

- Boolean queries have three spellings: a sentence (`player visited camp`), an infix word (`player has rope`)
  and a sigil (`@CanPickLock`).
- Hub selectors use sentence forms without grouping; `and` and `or` are reserved tag names.
- Tags are not story names. `@tags` accepts spaces inside a tag, such as `@tags north gate`
  giving one tag. A tag operand in `@hub` cannot contain whitespace, parentheses or commas; spaces
  separate tags and the `and`/`or` selector words.
- Manipulator names are scanned up to `#` or `(` instead of with the shared name rules.
- Only `#one-many` takes arguments; there is no general multi-argument manipulator support.

## Structural markers

These markers select a construct rather than taking part in arithmetic. Their precedence is
**structural**: line directives are recognized before prose formatting; braces inside prose are
recognized before bold and italic formatting. Each row gives its arguments and boundaries.
Escaping follows the quote/prose rules above: a leading backslash before ASCII punctuation is
handled as reader text, so `\* [Go] -> hall` is prose rather than a choice.

| Marker | Meaning, context and arguments | Canonical example | Diagnostics |
|---|---|---|---|
| `===` | Start a declaration on its own line; followed by one ID. `@fragment` or `@partial` marks a reusable passage instead of a scene. | `=== camp.arrival` | TW1008 invalid ID; TW3010 duplicate; TW3001 text before a declaration. |
| `@` | Metadata directly after a header. `fragment` and `partial` mark reusable passages and take optional comma-separated tags; they permit no other metadata, and a declaration takes only one of them. For scenes, `title` takes plain line text for the heading; `choice-label` takes reader text for hub choices and textless `* -> scene` choices. Hub choices fall back to `title`, then the scene ID. `hub-effect` takes one or more semicolon-separated effects on an offered scene; they run as one batch only when its generated hub choice is selected. `requires` takes a condition with optional trailing `, shown ["reader text"]`; a skill-check's own `, hidden` modifier stays inside the expression. `tags` are comma-separated; `priority` is an integer; `once` takes no argument; `hub` takes a tag or a tag list joined with `and` or `or`; `hub-limit` is a positive integer with `hub`. The shown text replaces the choice text only while its requirement is false. | `@hub-effect var:leads += 1; set flag:witness-questioned` | TW1006 misplaced, duplicate or invalid metadata or shown clause; effect syntax and names use the effect diagnostics; TW3017 untagged hub effect; TW1002 invalid priority; expression errors for conditions. |
| `->` | Divert in a scene, choice or check outcome; takes one scene ID or `END`. A scene-level divert enters its destination automatically. An entry-check outcome targeting a scene pauses for **Continue**; `END` finishes in that frame. Choice checks follow their selected outcomes without an extra pause. Later scene steps do not run. Conditional early exits precede choices; there is no fallback/gather. | `-> camp.arrival` | TW1010 missing target; TW1008 invalid ID; TW2002 unknown target; TW3011 after choices. |
| `:::` | Opens and closes a `skill-check` block. Its `success:` and `failure:` outcomes are attached to the block; each outcome may contain effects and a divert. Append `, hidden` to the check to suppress its note. | `::: skill-check perception dc 12, hidden` | TW1012 unsupported or unclosed block; TW1009 missing or misplaced outcome. |
| `*` | Interactive choice at the start of a line (`* ` or `*[`). A prose `[label]` is optional with an explicit `->` target; a bare `* -> scene` uses the destination's `@choice-label` if present, otherwise the label is **Continue**. `* -> END` still shows **Continue**. At most one `(requires condition[, shown ["reader text"]])` and one `{ effects }` work on either form, in either order before the terminal divert or skill check. The opening `(requires ` is exact. The optional shown text is reader text that replaces the label only while the requirement is false. A choice skill check needs a label and may append `, hidden`. This is not multiplication in this context. | `* [Go] (requires skill-check perception dc 12, hidden, shown "Need a clue.") -> hall` | TW1011 malformed, duplicate or misplaced choice clause; TW3003 no usable target. |
| `[` `]` | Bound a choice label; its contents are reader text with substitutions and formatting. Balanced inner brackets are literal text; the scanner skips backslash-escaped brackets and inline constructs. | `* [Open [the] door] -> hall` | TW1011 missing closing bracket. |
| `>` | Starts dialogue with a character ID and `:`; consecutive `>` lines continue that speech. A bare `>` starts another paragraph; further consecutive bare `>` lines add vertical space. Not a block quote. | `> guide: Follow me.` | TW1007 malformed speech; TW1018 missing speaker separator; TW2001 unknown character. |
| `~` | Effect batch at the start of a line; executes in source order. Triggers settle after the whole semicolon-separated batch. | `~ var:coins += 1` | TW1003 malformed effect; TW3011 after choices; name/type errors. |
| `{` `}` | In prose, delimit a substitution or `if`/`else`/`/if`; in choices and outcomes, delimit effects. Block conditions occupy their own lines. Escape literal prose braces as `\{` and `\}`. | `{if player:hp > 0}Ready{else}Rest{/if}` | TW1004 unclosed brace; TW1005 unmatched condition; TW1011 unclosed choice effect; TW1009 unclosed outcome effect. |
| `{partial id}` | On its own line in a scene, insert a named partial's text, conditions and effects at that point. Uses resolve across files and may repeat; fragments and partials cannot contain partial uses. Partial effects settle triggers like other effect lines; a trigger divert stops the containing scene, skipping the rest of the partial and the lines after the use. | `{partial shared.toll}` | TW1023 malformed or not on its own line; TW1019 inside a fragment or partial; TW2017 unknown or wrong-kind name. |
| `{for name in character:inventory}` / `{for N}` / `{for name in N}` / `{/for}` | Structural block-line construct: `name` is a bare name and `N` is a number expression. An inventory loop runs once per held inventory group in declaration order; its name works like an item variable for that pass. Any declared character's inventory can be a source; the group belongs to that character. A counted loop evaluates its count once and runs at most 10,000 passes; an optional name is a read-only number starting at 1. Counts at or below zero and computed fractions skip the body. Computed whole counts above 10,000 are capped; literal counts above 10,000 or with a fractional part are errors. A divert stops the loop. A loop name is scoped to the written body, excluding inserted partials and fragments. Counted loops cannot contain choices; inventory loops containing choices may contain only choices and conditions whose branches contain only choices. | `{for gear in player:inventory}` … `{gear#a}`, `{gear:name}`, `* [{gear#a}] { var:chosen = gear } -> next` … `{/for}`; `{for 3}` … `{/for}`; `{for round in var:rounds + 1}` … `{round}` … `{/for}` | TW1005 unbalanced or inline block directive; TW1016 nesting over 64; TW2001 unknown character; TW1024 invalid header, name, literal count, assignment to a pass number or counted-loop choice; TW3011 for non-choice content in a choice loop. |
| `{fragment id}` | Insert a named fragment. Only a direct use in a prose paragraph can insert multiple blocks; inline-only slots accept empty or single-paragraph fragments. Uses resolve across files and may nest or repeat; nesting is limited to 64. Inside image alt text, inserted content cannot add images or formatting. In expression strings and `#one-many` arguments, the fragment must be empty or one single-line paragraph of text and substitutions; its substitutions stay live. | `You reach {fragment shared.street} before dusk.` | TW1020 invalid use or incompatible fragment body; TW1021 cyclic reference; TW1022 nesting over 64; TW2009 unknown or wrong-kind name. |
| `{image(...)}` | Construct image media in any narrative-template context, including choices and dialogue. Required quoted literal path and optional quoted alt, comma-separated. Alt uses the prose template language and cannot contain a nested image. Append `#decorative` only when the image has no descriptive alt text. Whitespace before `(` is allowed. This is a dedicated media construct, not a general function-call language or a property read. | `{image("maps/camp", "{guide:first-name} at the camp")}` or `{image("ornament.png")#decorative}` | TW1014 malformed call/escape, unsupported manipulator or nested image; TW2015 contradictory alt; TW2016 inaccessible choice label. Asset validation uses TW2010–TW2014. |
| `:::` | Delimit a skill check executed at this line. Opening takes `skill-check [actor] skill dc number-expression`; closing line has only `:::`. Both outcomes are required; an entry outcome without a target continues at the next line. | `::: skill-check perception dc 12` (close with `:::`) | TW1012 unknown/unclosed block; TW1009 missing outcomes; TW3011 after choices. |
| `:` in labels | Separates skill-check outcome labels from their contents: `success:`, `failure:`. Not a property read in this context. | `success: -> hall` | TW1009 misplaced/missing outcomes. |
| `//` | Comment when it begins a trimmed line; the rest of the line is ignored. It is not a trailing-comment operator. | `// The guard remembers this.` | None for comment contents. |

`END` is the reserved divert destination that ends the story, not a scene declaration.
`skill-check` and `dc` are words, not new sigils. On a choice, write
`* [Climb] skill-check athletics dc 14` and follow it with `success:` and `failure:` lines.
Choices form the final block, optionally nested in conditions. Every choice and choice-check outcome
requires an explicit target (TW3003). Block conditions select a branch once; inline conditions evaluate
at their prose line. Unreachable steps after a guaranteed exit produce warning TW3012.
Unknown names, incorrect types and malformed expressions can also produce the expression diagnostics
below. See [error codes](diagnostics.md) for the complete messages.

If `shared.street` has the paragraphs `a cobbled lane.` and `The lamps come on`, the example above
renders as `You reach a cobbled lane.` and `The lamps come on before dusk.` in separate paragraphs.
Host text joins only a paragraph at the corresponding end of the fragment. If that end is speech
or a block `{if}`, the host text stays in its own paragraph. Inserted block conditions remain block
conditions. See the [syntax reference](talemark-syntax.md#2-scenes) for the complete example.

A speech block continues across each consecutive `>` line. Use a bare `>` to separate paragraphs; colons
on continuation lines are ordinary dialogue punctuation. Any non-`>` line ends the block, so leave a blank
line before another character speaks:

```tale
> guide: Tuesday: it's my least favorite day.
>
> Step 1: Stay low.

> player: Understood.
```

## Value and expression operators

Precedence numbers refer to the [binding order](#binding-order) below. **Structural** means the
operator belongs to a surrounding construct; **name** means it is part of a token, not an operation.
No expression operator has an escape that turns it into a name. Put literal punctuation in text,
using the quoted-text rules when it is inside syntax.

| Operator | Meaning, context and arguments | Binding | Canonical example | Diagnostics |
|---|---|---|---|---|
| `:` | Access a named value/property in expressions and substitutions; also select an effect target. Repeats for nested access. Never use `.` instead. | 1 | `{faction:explorers-guild:standing}` | TW2001 unknown name/property or old spelling; TW2004 undeclared flag/variable. |
| `.` | Group words within one identifier, never access a property. | Name | `{item:weapon.knife}` | Invalid identifiers produce TW1001 in expressions, TW1008 for scenes, TW4003 in YAML. |
| `-` in names | Separate groups within a name; not subtraction. | Name | `{player:first-name}` | Same identifier diagnostics as `.`. |
| `#` | Numeric modifier after an expression, or a text manipulator at the end of a substitution. Numeric modifiers return whole-number-valued numbers and remain usable in arithmetic and comparisons; text manipulators return text or formatted text. Each chain runs left to right. Inside quoted text `#` is literal content unless it is inside a substitution. | After a numeric expression; text manipulators follow the value and any numeric modifiers | `{(var:loss)#round-up}`; `{(0.6)#round#one-many("point", "points")}` | TW2006 invalid modifier, argument syntax, value or incompatible chain. |
| `(` `)` | Group an expression; also bound manipulator arguments, choice conditions, and hub tag groups. | 1 for grouping; otherwise structural | `{(var:coins + 1) * 2}` | TW1001 expression mismatch; TW2006 manipulator; TW1011 choice; TW1006 hub. |
| `"` | Bound text literals, manipulator string arguments and image arguments. All decode `\"` and `\\`; no single-quoted Talemark string form. | 1 | `{("a # literal")#capitalize}` | TW1001 malformed expression; TW2006 malformed manipulator; TW1014 malformed image; TW1004 enclosing brace not found. |
| `\` | Escape a quote or backslash inside strings; also escape braces in expression strings and `#one-many` arguments, or ASCII punctuation and symbols in reader text. | During text scanning | `Literal \{braces\}` | Unsupported string escapes are errors; unescaped `{` can cause TW1004. Not a numeric or boolean operator. |
| `,` | Separate metadata tags, hub arguments, image arguments and manipulator arguments; also introduces the skill-check `hidden` modifier or a requirement's trailing `shown` clause. Each construct defines its own values. | Structural | `{if skill-check perception dc 12, hidden}` | TW1014 invalid image; TW1006 invalid hub or `shown` clause; TW2006 for manipulator arguments; expression errors for invalid check modifiers. `#one-many` is the only manipulator that takes multiple arguments; general multi-argument support is not implemented. |
| Unary `-` | Negate one number. | 2 | `{var:coins + -3}` | TW2003 non-number; TW1002 oversized literal. |
| `*` `/` | Integer multiplication and division; two numbers. A slash also appears in `{/if}` and `//` comments, with structural meanings. | 3 | `{var:coins / 2}` | TW2003 non-numbers; TW1001 missing operand. |
| `+` `-` | Integer addition and subtraction; two numbers. Space subtraction away from names. | 4 | `{var:coins - 1}` | TW2003 non-numbers; TW1001 missing operand; TW2004 if an unintended hyphenated variable is undeclared. |
| `==` `!=` | Equality/inequality of matching types (number, boolean, text or tier). | 5 | `{if item:rope == "Rope"}Found it.{/if}` | TW2003 mismatched types; TW1001 malformed expression. |
| `<` `<=` `>` `>=` | Ordered comparison of numbers or reputation tiers. | 5 | `{if faction:guild:tier >= friendly}Welcome.{/if}` | TW2003 mismatched/unordered types; faction values suggest `:standing` or `:tier`; TW1001 malformed expression. |
| `not` | Negate a boolean condition. | 6 | `{if not player visited camp}New here.{/if}` | TW2003 non-boolean; TW2002 unknown scene. |
| `and` | Both boolean conditions must hold. | 7 | `{if player:hp > 0 and player has rope}Climb.{/if}` | TW2003 non-booleans. |
| `or` | At least one boolean condition must hold. | 8 | `{if flag:ready or player:hp > 0}Go.{/if}` | TW2003 non-booleans; TW2004 undeclared flag. |
| `has` | Inventory predicate: character ID on the left, item ID or item variable on the right, followed by an optional numeric quantity. Without a quantity, checks for any positive holding; with one, checks whether the quantity held is at least the specified value. The quantity is a numeric expression through addition/subtraction; comparisons and boolean operators follow the predicate. | 1 | `{if player has rope 2}Ready.{/if}` | TW2001 unknown character/item; TW2003 non-numeric quantity or non-item variable. |
| `player visited <scene>` | Boolean predicate with one bare scene ID. | 1 | `{if player visited camp}Back again.{/if}` | TW2002 unknown scene; other-character subjects are unsupported. |
| `player first-visit <scene>` | Boolean predicate with one bare scene ID; sugar for `<scene>:player:visits == 1`. `first-visit` is recognized only after the subject, so it is not reserved: `flag:first-visit` and a scene named `first-visit` still work. | 1 | `{if player first-visit camp}Everything here looks unfamiliar.{/if}` | TW2002 unknown scene; TW1001 missing scene ID; other-character subjects are unsupported. |
| `scene:player:visits`, `<scene>:player:visits` | Numeric visit count for the owning or named scene. | 1 | `{if camp:player:visits > 1}Back again.{/if}` | TW2002 unknown scene; TW2003 non-number in numeric operations. Manifest expressions with no owner use the current scene. |
| `item:<id>:<property>` | Current custom item definition value with its declared scalar type. | 1 | `{if item:rope:weight >= 2 and item:rope:magical}Use the charm.{/if}` | TW2001 unknown item/property; TW2003 wrong type. |
| `character:inventory:item`, `character:inventory:item:name` | Shared item display name for any declared character. | 1 | `{if player:inventory:rope == item:rope}Found it.{/if}` | Reads the definition even when not held; unknown character or item is TW2001. |
| `character:inventory:item:count` | Numeric quantity of an item held by any declared character. | 1 | `{if player:inventory:rope:count >= 2}Enough rope.{/if}` | Reads 0 when not held; unknown character, item or property is TW2001; read-only, use `give` or `take`. |
| `character:inventory:item:<property>` | Held item's declared custom property. | 1 | `{if player:inventory:sword:durability < 20}Your blade is chipped.{/if}` | Divisible items read their single tally, non-divisible items read the front group. Unknown character/item/property is TW2001. Reads the current definition value when unheld. |
| `var:<id>` (item variable) | A variable initialized with unquoted `item:<id>` under `vars:` or first assigned `item:<id>` remembers the item. Substitution displays its name; an item operand accepts it in `has`, `give`, `take` and `character:inventory:var:<id>:count`. A group reference targets that group. | 1 | `~ var:chosen = item:sword`; `{player:inventory:var:chosen:count}` | TW2003 in a numeric context; TW4003 for malformed manifest initializers, TW4005 for unknown items. Unset, removed items and missing groups hold nothing. |
| `var:<id>:<key>` | Property read or assignment through an item variable: the current definition value for an item, the held value for a group. | 1 | `{var:chosen:sharpness}`; `~ var:chosen:sharpness -= 1` | TW2001 unknown key or non-item variable; TW2003 conflicting scalar types or incompatible assignment. Nothing or a missing property reads the scalar default and cannot be changed. A plain item's `name` cannot be changed; a held group changes one copy, or the whole divisible tally. |
| `var:<id> == <item-id>`, `var:<id> != <item-id>` | Item identity comparison. An item variable or a loop name can be on the left. The right-hand item ID can be bare, including `true` or `false`, or written `item:<id>` to avoid expression keyword conflicts. | 5 | `{if var:chosen == sword}A blade.{/if}` | TW2001 unknown item; TW2003 non-item operand. Nothing equals no item. |
| `@` in expressions | Named boolean predicate registered by a C# story project; no arguments. Distinct from line metadata. | 1 | `{if @CanPickLock}Try the lock.{/if}` | TW2005 unregistered predicate. |
| `=` `+=` `-=` | Assign to a stat, variable, held item property, item-variable property or item definition property; add or subtract a number. Boolean/text properties and text variables support `=` only. Not comparison. | Structural | `~ player:hp -= 3`; `~ item:sword:sharpness = 8`; `~ player:inventory:sword:sharpness += 2`; `~ player:inventory:bottle:name = "partly full"`; `~ var:weather = "stormy"` | TW1003 malformed effect; TW2001 inventory count, item name or undeclared property assignment; TW2003 incompatible types or non-numeric `+=`/`-=`. |
| `;` | Separate effects inside an effect list, not prose sentences or arguments. | Structural | `* [Pay] { var:coins -= 1; set flag:paid } -> hall` | TW1003 malformed effect; TW1001 unexpected trailing text. |

Effects also use `set flag:id`, `clear flag:id`, `give character item [number-expression]` and
`take character item [number-expression]`. An omitted inventory quantity is one. These are word
commands, not additional sigils.
Items marked `divisible: true` keep exact fractional amounts; other item
quantities round each incoming amount to the nearest whole number, halves away from zero.
Resource-category stats keep exact values, while other stats and check difficulty round each
incoming amount the same way. A resource used in a check is rounded for that check only.

Variable assignment can introduce number or text state without YAML declarations.
Discovery is story-wide; implicit text starts empty until an assignment executes.
The first declaration fixes the type and assignments copy values, not live links.
See [declaration ordering and inference](talemark-syntax.md#declaring-variables-in-talemark).

### Binding order

From tightest to loosest:

1. Parenthesized expressions, literals, references, `has`, `player visited <scene>`, `player first-visit <scene>`, named predicates.
2. Unary numeric `-`, then a postfix numeric modifier (`#round`, `#round-up`, `#round-down`).
3. `*`, `/`.
4. `+`, binary `-`.
5. One comparison (`==`, `!=`, `<`, `<=`, `>`, `>=`); comparisons do not chain.
6. `not`.
7. `and`.
8. `or`.

Arithmetic at the same level groups left to right: `8 - 3 - 1` is `(8 - 3) - 1`.
`not player:hp > 0` means `not (player:hp > 0)`. Use parentheses when the intended grouping
is not obvious. Numeric modifiers apply after a unary minus and before arithmetic operators, so
`-0.1#round-up` rounds the negative value. Parenthesize compound expressions before a modifier,
as in `(player:hp * 0.1)#round-up`. Expressions allow at most 256 nested groups, prefix operators
and numeric postfix modifiers combined (TW1016 beyond the limit). In a substitution, the numeric
expression is evaluated before its numeric modifiers and then its text modifiers. `#round#one-many(...)`
first rounds the number, then selects wording from that result; `#upper#lower` applies upper case,
then lower case.

### Manipulator arguments

Manipulator arguments use the shape `#name("first", "second")`: commas separate double-quoted
arguments. Argument values belong to the manipulator; they are not globally reserved names.
Each manipulator validates its own supported values and reports a clear diagnostic for invalid ones.
Today only `#one-many` takes arguments; numeric modifiers and other text manipulators take none.
Passing arguments to any of them is an error.

Pronoun forms are properties, not manipulators; for example,
`{player:pronoun:possessive-pronoun:independent}` gives *hers*. The selector
`#one-many("singular", "plural")` requires exactly two quoted strings, singular
first and plural second. A number-valued expression selects the first string when
its displayed value is `1`; every other displayed value selects the second.
This includes inventory counts, stats, number variables and arithmetic.
Pronoun references select from the effective
pronoun set's `agreement` at render time; singular they uses plural agreement.
On an item-name reference or item variable, `{item:pants#one-many("is", "are")}`
or `{var:word#one-many("is", "are")}` selects from item `name-agreement` instead.
Character names, text variables and other non-number values are not selector
targets. Empty strings are allowed. Following
text manipulators operate on the selected text, for example
`#one-many("has", "have")#capitalize`.
The selected argument can contain substitutions, for example
`{var:count#one-many("{item:stone#lower}", "{item:stone#lower}s")}`. Literal braces are
`\{` and `\}`.
This is dedicated two-string selector support, not generalized multi-argument parsing.
Other built-in manipulators take no arguments:
`#capitalize`, `#upper`, `#lower`, `#a`, `#the`, `#this`, `#that`, and the generic text `#possessive`.
`#a` uses `some` for plural/uncountable names; `#this`/`#that` use `these`/`those`
for plural agreement. `#the` always prefixes `the`. Original item grammar stays
attached throughout a substitution chain and follows item variables and held
item references. Text variables use text rules. See
[item-name grammar](talemark-syntax.md#item-name-grammar) for defaults and the
complete table. There is no article inference, noun inflection or count phrasing.
Plain `pronoun` is the subject form, also accessible as `pronoun:subject`.
See the [pronoun forms table](talemark-syntax.md#3-substitutions).

Completion offers `subject`, `object`, `possessive-pronoun` and `reflexive` after
`character:pronoun:`, then `determiner` and `independent` after
`character:pronoun:possessive-pronoun:`. Both possessive properties are explicit; neither is a default.
Completion currently offers `one-many` on pronoun and item-name references; the
same selector is valid after number-valued expressions. Its strings are author
text, not finite argument suggestions. Numeric expressions also complete the three numeric
modifiers; hover describes their exact rounding behavior.
Wrong targets, missing strings and extra arguments produce TW2006.

### Image syntax

Images use `{image("path", "alt text")}`, with optional alt text, in every
narrative-template context. The path stays literal. Alt text is rendered with the prose template
language where the image appears; under the [reader-text grammar](#reader-text-grammar)
it is always reader text. It constructs media; it is not an expression function returning text.
The value is the media node, with no arithmetic precedence or `#` chaining. Its strings decode
`\"` and `\\` once. Alt text also treats `\{` and `\}` as literal braces. Quoted paths can contain
filename punctuation without becoming story identifiers.
`{image:name}` still means the `name` property of a character called `image`.
There is no `@image` directive, and the Markdown `![alt](path)` form is rejected (TW1015).
Images can appear anywhere reader text can, except inside alt text; plain-text fields such as
`@title` do not accept them.

## Prose formatting and Markdown images

These formatting delimiters use Talemark's
[reader-text grammar](#reader-text-grammar) below, not a general Markdown parser.

| Marker | Meaning, arguments and context | Binding and escaping | Canonical example | Diagnostics |
|---|---|---|---|---|
| `**...**`, `__...__` | Bold prose, choice labels or dialogue. | Inline formatting after brace parsing; backslash can escape formatting punctuation. | `**Danger**` | Unmatched formatting markers generally remain text, not a Talemark error. |
| `*...*`, `_..._` | Italic prose, choice labels or dialogue. A leading `* ` is a choice instead. | Same formatting stage and escaping. | `*Quietly*` | Same unmatched-marker behavior. |
| Backticks | Ordinary reader text; they have no formatting or escaping role. | Literal punctuation. | `` `torch` `` | None. |
| `![alt](path)` | Rejected Markdown image form. | Detected after brace parsing, with the diagnostic mapped back to the author's source. | Use `{image("torch", "A torch")}`. | TW1015 reports unexpected reader-text syntax. |
| `[text](target)` | Literal reader text; it is not a hyperlink feature. | No link parsing or target validation. | `[Go](https://example.org)` | None. |

## Reader-text grammar

CommonMark is not the specification. Anything not listed here is literal text.
The [parser rationale](../developer/architecture.md#reader-text-parser-rationale) explains why
Talemark owns this grammar.

### Text units

Reader text is parsed one *text unit* at a time:

- **Paragraph**: consecutive prose lines, ended by a blank line or a line directive. A `//`
  comment line is skipped without ending the paragraph. Leading spaces and tabs are preserved,
  trailing whitespace is trimmed, and each authored line break renders as a line break. Between
  prose or speech blocks, each consecutive blank line after the first adds a visual spacer.
- **Speech text**: the rest of a `>` line after the speaker's `:`, or after `>` on a continuation.
  One space immediately after the marker is a delimiter; any further spaces or tabs are preserved.
  Trailing whitespace is trimmed. The first bare `>` separates paragraphs; additional consecutive
  bare `>` lines add spacers between them.
- **Choice label**: the contents of the label brackets.
- **Image alt text**: the second quoted argument of `image(...)`.

Formatting and inline conditions never cross a text unit's boundary. An inline construct may span
lines only inside a paragraph. Block directives, including block `{if}` lines, are single lines.
Directives may be indented, and whitespace-only lines remain blank. Prose and speech wrap to fit
the player; tabs use four-space stops. Spacers are hidden from assistive technology. Blank lines
after scene headers or metadata, before choices or diverts, at scene ends and between choices do
not add spacers. Comments and effects are not text blocks; individual blank lines around them do
not add spacers.

### Order of recognition

1. Line directives decide the text units.
2. Within a unit, a single left-to-right scan recognizes escapes, inline constructs, then emphasis
   and strong delimiters. Inline constructs are atoms: a `*` or `_` inside `{ }` is never formatting.
3. Inline `{if}`, `{else}` and `{/if}` pair only with markers in the same formatting span.
   Otherwise they report TW1005. Inline conditions nest at most 64 deep (TW1016).

### Escapes

A backslash before any ASCII punctuation or symbol character quotes exactly that character. The
backslash is removed, and the character is literal rather than opening syntax. `\\` therefore
shows one backslash. Backslashes before letters, digits, whitespace or non-ASCII characters stay
visible: `C:\stories`, `\a` and `\—` display as written. This applies in prose, dialogue, choice
labels and image alt text. A quoted image path remains strict; a quoted alt also uses `\"` for a
quote. Unknown letter escapes in alt text remain literal.

A line-ending unpaired `\` reports TW1017; remove it because line breaks render as written. A
line-ending `\\` shows one literal backslash and is not an error. A line whose content renders
empty, such as a false inline conditional on its own line, does not leave an empty line. A blank
line still ends the paragraph.

### Emphasis and strong

- `*` and `_` are the only delimiter characters. A *run* is a maximal sequence of the same
  character that is not escaped and not inside an inline construct.
- A run of one marks emphasis and a run of two marks strong. A run of three or more is literal, so
  write `**_both_**` instead of `***both***`.
- A word character is a Unicode letter or digit. Treat the start and end of a text unit as
  boundary characters that are both non-word and non-whitespace. A run **can open** when its next
  character is not a boundary and not whitespace, and its previous character is not a word
  character. A run **can close** when its previous character is not a boundary and not whitespace,
  and its next character is not a word character.
- Scan left to right with a stack of open runs:
  1. If a run can close and matches the innermost open run in both character and length, it closes
     that run.
  2. Otherwise, if it can close and matches any farther-out open run, it is literal; it neither
     closes that outer run nor opens a new span.
  3. Otherwise, if it can open, push it. This includes a run that can close but matches no open
     run; if it remains unmatched at the end of the unit, it is literal.
  4. Otherwise, it is literal. Any open runs left at the end of the unit are also literal.
- So `2*3*4`, `snake_case` and `word*inner*word` are literal. Nested spans work. Crossing spans
  are literal at the crossing run and never close an outer span or reinterpret that run as an
  opener.
- Matched spans nest at most 64 deep. A deeper opening run reports TW1016 and is literal.
  Unmatched opening runs remain literal and do not count toward this limit.

### Quotes, parentheses and brackets

In reader text, `"`, `'`, `(`, `)`, `[` and `]` are typography, not strings or groups. Only a
choice label's own brackets have structure. The label scanner counts nested unescaped `[` and `]`,
skips escaped characters, and skips inline constructs, including their quoted strings. The label
ends at the bracket that balances the opening one, so `[Open [the] door]` displays
`Open [the] door`. An unbalanced inner bracket needs `\[` or `\]`; otherwise TW1011 reports the
missing `]` at the label's opening bracket. A suggested insertion point is given only for one
clear later clause boundary; quotes in the label remain typography.

### Inline constructs and recovery

`{` opens an inline construct, which ends at its matching `}`. Nested braces and quoted strings
inside it are skipped. Within a paragraph the construct may span lines, and newlines count as
whitespace, so multiline conditions and arguments work. Talemark has no line-continuation
character.

- An unclosed `{` reports one TW1004 at the brace. The rest of the text unit is literal text, and
  editor analysis still analyzes the partial expression.
- A stray `}` is literal text without a diagnostic.
- An error inside a closed construct reports at the author's source position, and scanning
  continues after the `}`.
- Every diagnostic maps to the original source line and column, including multiline paragraphs
  and quoted alt text.

### Unsupported Markdown

Headings, setext underlines, thematic breaks, lists, block quotes inside prose, reference
definitions, links, autolinks, HTML, entities and numeric character references are literal text.
None of them consumes or hides author text. The one exception is the simple legacy image form.
TW1015 matches only this exact, single-line shape, with no whitespace between its delimiters:

1. `![`
2. Alt text, possibly empty, containing no backslash, `[`, `]`, `{`, `}`, CR or LF. Other
   characters, including quotes and whitespace, are allowed.
3. `](`
4. A nonempty path containing no whitespace, `(`, `)`, backslash, double quote, `{`, `}` or
   line break.
5. `)`

The scanner looks for `![` from left to right. If the following text does not match the shape,
that `!` is literal and scanning resumes at the next character; a later independent `![` can
still match.
The matcher does not balance or unescape brackets or parentheses. A nested bracket in alt text,
an escape such as `![a\]](p)`, a nested parenthesis such as `![a](p(q))`, or any line break makes
the whole candidate literal. It does not decode Markdown escapes or entities. TW1015 points at
the opening `!` and reports unexpected reader-text syntax.

### Image alt text

Alt text always uses this grammar, whether or not it contains `{`. The reader sees plain text:
formatting is dropped, and backticks remain ordinary text. Its escapes are `\"` plus the
reader-text punctuation rule; unknown letter escapes remain literal. A nested `{image(...)}` still
reports TW1014. Missing-alt warnings are decided from the authored alt, not the rendered text.

### Example corpus

These examples show how the grammar reads tricky input; the compiler's tests cover each one.
A ⏎ marks a line break in the source. `[I: ...]` is emphasis and `[B: ...]` is strong.

| # | Input | Result |
|---|---|---|
| 1 | `Lost line` ⏎ `---` | `Lost line` ⏎ `---` |
| 2 | `Lost line` ⏎ `-` | `Lost line` ⏎ `-` |
| 3 | `[Inventory]: empty` | Literal. |
| 4 | `[the inn][1] is here` | Literal. |
| 5 | `[Go](https://example.org) now` | Literal. |
| 6 | `&amp; &copy; &#65;` | Literal. |
| 7 | `<b>tag</b>`, `https://example.org` | Literal. |
| 8 | `# Not heading`, `- not list`, `1. not list` | Literal. |
| 9 | `2*3*4 and snake_case_name` | Literal. |
| 10 | `word*inner*word` | Literal. |
| 11 | `***both***` | Literal; write `**_both_**`. |
| 12 | `**bold *italic* bold**` | `[B: bold [I: italic] bold]` |
| 13 | `*a **b* c**` | `*a [B: b* c]` |
| 14 | `**unclosed and *also` | Literal. |
| 15 | `_under_ and __strong__` | `[I: under] and [B: strong]` |
| 16 | ``` `code {player:first-name} **x**` ``` | `` `code Ada [B: x]` `` |
| 17 | ``` `a \{b\} c` ``` | `` `a {b} c` `` |
| 18 | ```` `` a`b `` ```` | ```` `` a`b `` ```` |
| 19 | `\* \_ \[ \] \{ \} \\` | `* _ [ ] { } \` |
| 20 | `\. \# \> \& \a` | `. # > & \a` |
| 21 | `line one\` ⏎ `line two` | TW1017; remove `\` and the authored newline remains. |
| 22 | `She said "hi" (quietly) [aside]` | Literal. |
| 23 | `* [Open [the] door] -> END` | Label `Open [the] door`. |
| 24 | `* [Open [door] -> END` | TW1011. |
| 25 | `* [Say "hi" (quietly)] -> END` | Label `Say "hi" (quietly)`. |
| 26 | `* [Open \] door] -> END` | Label `Open ] door`. |
| 27 | `Hello {player:first-name` | TW1004; the rest is literal. |
| 28 | `Close } stray` | Literal. |
| 29 | `{if true}**a{else}b**{/if}` | TW1005. |
| 30 | `{if flag:a and` ⏎ `flag:b}Both.{/if}` | Works. |
| 31 | `{image("portrait", "**The guide**")}` | Alt `The guide`. |
| 32 | `{image("portrait", "**{guide:first-name}**")}` | Alt `Bea`. |
| 33 | ``` {image("portrait", "`code` and \\ slash")} ``` | Alt ``` `code` and \ slash ```. |
| 34 | `{image("portrait", "a \* b")}` | Alt `a * b`. |
| 35 | `![A torch](torch)` | TW1015. |
| 36 | `![a [b]](p)` | Literal. |
| 37 | `![a\]](p)` | Literal. |
| 38 | `![a](p(q))` | Literal. |

## Dotted-prefix completion

In a recognized reference position, completion filters on the whole typed name, including dots.
With items `weapon.knife`, `weapon.sword` and `rope`, `{item:weapon.` offers only the two
`weapon.*` items. The dot is part of the replacement range, not a traversal into another object.
The same prefix filtering applies to scene targets, character references, stats, factions, flags
and variables in their recognized positions.
This filtering applies only in recognized reference positions, not in plain prose, new declarations
or arbitrary quoted strings.

## Not Talemark syntax

Checkpoints and autosaves have no Talemark syntax. Autosave is configured in the manifest, and a
trigger with `save: true` keeps a checkpoint; see [Writing stories](../guide/writing-stories.md).
`@once` controls hub eligibility, not saving.

## Planned changes

These are tracked but not built. Until they ship, the rules above are the whole language.

- Syntax consistency ([#184](https://github.com/squid-farm/talewright/issues/184)): whether speech and
  choice labels move to quoted reader text, one spelling for boolean queries, aligned tag
  rules, and further manipulators.
- Typed, extensible manipulators, including registration and shared name rules for manipulator names
  ([#193](https://github.com/squid-farm/talewright/issues/193)).
- Formatting beyond bold and italic ([#200](https://github.com/squid-farm/talewright/issues/200)).

New syntax follows the [language-change checklist](../developer/language-changes.md) and needs a scoped
issue before implementation.
