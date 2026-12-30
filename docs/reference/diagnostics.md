# Error codes

Every problem Talewright reports has a code and a location:

```text
chapters/03-temple.tale:14:23: error TW2002: Unknown scene 'temple.hal'.
└── file ─────────────┘ │  │         └ code ┘ └ message ──────────────┘
                     line column
```

**Errors** stop the story from loading. **Warnings** (marked ⚠) don't, but usually point at a mistake.
Hints and informational notices are non-blocking. Talewright reports only mistakes it can be certain
of from the source. It trusts your conditions and variables to do what you intend; problems that
depend on how a playthrough goes, such as a scene where no choice is available, show up when you playtest.
When you see several errors, fix the first one and check again: one mistake can cause others.

For contributors: codes are defined in the `CompilerDiagnosticCodes`, `AuthoringDiagnosticCodes`,
`LanguageServerDiagnosticCodes` and `CliDiagnosticCodes` catalogs. Tests check the tables on this
page against them.

## TW1xxx: writing mistakes in `.tale` files

| Code | Meaning | Usual fix |
|---|---|---|
| TW1001 | Something unexpected in an expression, including malformed strings and incomplete or extra property segments. | Check spelling and operators, e.g. `player:dex >= 12`. Close text strings with `"`. Expression strings accept `\"`, `\\`, `\{` and `\}`. A possessive pronoun property needs its final `:determiner` or `:independent`. |
| TW1002 | A number is too large, or `@priority` isn't a whole number. | Use a whole number. |
| TW1003 | Malformed effect. | Stats and variables use `=`, `+=` or `-=`. Flags use `set flag:x` / `clear flag:x`. |
| TW1004 | A `{` substitution or inline construct is never closed. | Close it. In Talemark 2 expression strings and `#one-many` arguments, write `\{` for a literal opening brace; write `\}` for a literal closing brace. |
| TW1005 | An unbalanced conditional or misplaced/unbalanced block directive (`{if}`, `{else}`, `{/if}`, `{for}` or `{/for}`). | Keep block directives on their own lines and match each opening directive with its closing directive. Inline conditions must open and close in the same paragraph; inline loops are not supported. |
| TW1006 | Bad scene metadata (`@title`, `@hub`, `@hub-limit`, `@hub-effect`, ...), including an invalid `shown` requirement clause, or scene metadata or a second kind marker on a fragment or partial. | Put metadata directly after the `===` line, once each. `@hub-effect` needs one or more valid effects and may appear once per scene; separate effects with semicolons. Fragments and partials take only one `@fragment` or `@partial` marker, with optional comma-separated tags. `@hub-limit` needs `@hub`. After the full requirement expression, use `shown` with optional double-quoted reader text. A skill-check's own `, hidden` modifier belongs inside the expression and comes before `, shown`. Empty `shown ""` text is allowed but warns that the scene will have no text. |
| TW1007 | Malformed dialogue line outside a speech block. | Start with `> who: text`, where `who` is a character id. |
| TW1008 | Invalid scene id. | Use the shared ASCII identifier form: start with a letter or `_`, then use letters, digits, `_`, and single `.` or `-` separators, e.g. `temple.entrance`. |
| TW1009 | Skill check outcomes are missing or misplaced, or an outcome effect block is unclosed. | Put both `success:` and `failure:` lines directly below the check and close each outcome's `{ effects }`. |
| TW1010 | `->` without a target. | `-> scene.id` or `-> END`. |
| TW1011 | Malformed choice or misplaced choice clause. | Use `* [label] (requires ...[, shown ["reader text"]]) { effects } -> target` or `* -> target` for **Continue**. Textless choices only allow a divert; wrap a conditional one in `{if}` or add a label to use requirements or effects. Use at most one requirement and one effect block, in either order before the divert or check. Spell `(requires ` exactly and close `]`, `)` and `}`. `shown` requires a requirement; after its comma use `shown` once, with optional double-quoted reader text. A skill-check expression may put `, hidden` before that trailing `shown`. An empty `shown ""` is allowed but warns that no text will be shown. |
| TW1012 | Unknown or unclosed `:::` block. | Only `::: skill-check` is supported, and it ends with `:::`. |
| TW1013 | Malformed skill check. | `skill-check [character] skill dc 12`. |
| TW1014 | Malformed image call, image path escape, unsupported image manipulator, or an image nested inside alt text. | Write `{image("path", "alt text")}` or `{image("path")#decorative}`. Quote each supplied argument; separate path and alt text with a comma. Paths use only `\"` or `\\`; alt text uses `\"` and the reader-text punctuation escape rule. Describe a picture in words instead of nesting `{image(...)}`. |
| TW1015 | Unexpected syntax in reader text, including the simple `![alt](path)` image form. | Use `{image("path", "alt")}` for an image. |
| TW1016 | An expression (including one inside an interpolated string), condition or formatting construct exceeds the safe parsing limit. | Reduce nesting. Expressions allow 256 levels; block and inline conditions and formatting spans allow 64. |
| TW1017 | A reader-text line ends with an unpaired backslash. | Remove the trailing `\`; line breaks render as written. |
| TW1018 | Speech for another character directly follows an open speech block. | Insert a blank line between different speakers. |
| TW1019 | A fragment contains a choice, divert, skill check or effect, or a partial contains a choice, divert or skill check. Neither kind may contain a `{partial id}` use, even inside a block condition. | Keep fragment content read-only; partials may also apply effects. Put interactive content and partial uses in a scene. |
| TW1020 | A fragment use is malformed or its output is incompatible with the insertion slot. | Use `{fragment id}` with one declared fragment. Insert multiple blocks directly in a prose paragraph, not in an inline-only slot. Image alt text also forbids inserted images and formatting. Expression strings and `#one-many` arguments accept only an empty fragment or one single-line paragraph of plain text, substitutions and nested fragment uses. |
| TW1021 | Fragment uses form a cycle, including in an unused fragment. | Remove a reference that leads back to an active fragment. |
| TW1022 | A fragment use exceeds the nesting limit of 64. | Reduce the number of nested fragment uses. |
| TW1023 | A `{partial id}` use is malformed or is not on its own line, such as inside a paragraph, speech or a choice label. | Put `{partial id}` alone on its own line in a scene, with one partial name. |
| TW1024 | Invalid `{for}` loop, including an invalid name or literal count, an assignment to a loop name, or a choice inside a counted loop. | Use `{for name in character:inventory}`, `{for number-expression}` or `{for name in number-expression}` and `{/for}` on their own lines. Loop names must be bare and non-conflicting, pass numbers are read-only, and count literals must be whole numbers no greater than 10,000. Choices are not allowed in counted loops. |

## TW2xxx: names and types

| Code | Meaning | Usual fix |
|---|---|---|
| TW2001 | Unknown name or property; also used for read-only assignment such as `item:<id>:name = ...`. | Fix the spelling, enable the ruleset that provides the stat, or declare the identifier in `story.talewright.yaml`. To use the current inventory group in a partial or fragment, [assign it to an item variable](talemark-syntax.md#loops) before the insertion. Use the documented [pronoun properties](talemark-syntax.md#3-substitutions), including the explicit possessive leaves `:determiner` and `:independent`. Item definition names and inventory counts are read-only; held `character:inventory:<item>:name` can be changed in Talemark 2. |
| TW2002 | Unknown scene. | Fix the spelling, or add the scene. |
| TW2003 | Wrong kind of value, e.g. assigning text or an item to a number, comparing incompatible values, using a non-item variable as an item operand, or using `+=`/`-=` on a text name. | Keep each variable's declared type. Text uses `=` and text-to-text `==` / `!=`; numbers retain arithmetic. Declare text with a quoted initial value under `vars:`. In Talemark 2, initialize an item variable under `vars:` with unquoted `item:<id>`, or omit the declaration and make its first assignment `item:<id>`. Use `player:inventory:var:<id>:count` for its count, and a bare item ID on the right of an item-variable comparison. |
| TW2004 | A flag or variable is checked but never set. | Fix the spelling, set it somewhere, or declare it under `flags:` / `vars:`. |
| TW2005 | Unknown `@predicate`. | Named predicates come from C# extensions; check the name or register it. |
| TW2006 | Unknown or invalid `#manipulator`, unsupported target, malformed arguments or incompatible manipulator chain. | Follow the manipulator's documented arguments and output type. `#one-many("singular", "plural")` requires exactly two quoted strings on a number-valued expression, pronoun, item-name reference or Talemark 2 item variable, with singular first. Numbers choose the first string when the displayed value is 1. Use `\"` for a quote and `\\` for a backslash inside either string; Talemark 2 arguments also accept `\{` and `\}` for literal braces. It does not work on character names, text variables or other non-number values. `#a`, `#the`, `#this`, `#that`, `#bold` and `#italic` take no arguments. Apply text manipulators before `#bold` or `#italic`; formatting manipulators are not allowed in plain-text fields such as image alt text and `#one-many` arguments. |
| TW2007 | A variable's number or text type cannot be inferred, e.g. a circular assignment chain without a known type. | Declare an initial value under `vars:` in the manifest, or fix the unresolved expression. Types are fixed; discovery never executes assignments. |
| TW2008 | An item-variable property is addressed through inventory. | Use `var:<id>:<property>` directly instead. |
| TW2009 | A `{fragment id}` use names no declaration or names a scene instead of a fragment. | Fix the name or declare it with `@fragment`. |
| TW2017 | A `{partial id}` use names no declaration or names a scene or fragment instead of a partial. | Fix the name or declare it with `@partial`. |
| TW2010 | Unsafe image path. | Use a relative path inside `images/`, with `/` separators and no parent traversal, absolute path, web address, query string or fragment. |
| TW2011 | Unsupported image format. | Use PNG (`.png`), JPEG (`.jpg` or `.jpeg`), or WebP (`.webp`). |
| TW2012 | Image file not found. | Put the file in the story's `images/` folder and match its path's case exactly. |
| ⚠ TW2013 | An extensionless image path matches several files. | Include the extension to choose explicitly. Otherwise the first match wins in `.png`, `.jpg`, `.jpeg`, `.webp` order. |
| ⚠ TW2014 | Descriptive image alt text is missing, empty or whitespace-only. | Supply descriptive alt text. The fallback is the filename without its extension, with runs of non-letter, non-digit characters replaced by a space and the result trimmed; case and camelCase are preserved. Names with no letters or digits use `Image`. Mark an intentionally decorative image with `#decorative` instead. |
| TW2015 | A decorative image also supplies descriptive alt text. | Remove the alt text or remove `#decorative`; an image cannot be both decorative and described. |
| TW2016 | A choice label contains only decorative images, so it has no accessible name. | Add label text, a substitution, or a descriptive image. Text, substitutions and conditions are trusted to provide the name; the compiler does not check what they render. |

Story compilation, `talewright validate` and editor analysis report these image
diagnostics consistently. TW2010–TW2014 point to the image path's opening quote;
TW2015 points to the decorative manipulator, and TW2016 to the choice label.
Malformed image calls receive syntax diagnostics instead of resolver errors. Editors
refresh the catalogue and diagnostics when files change. Lookup reads paths, not image
bytes; it does not validate file contents or render images. Successful compilation
stores the selected story-root-relative path in each media node, with literal alt text
or an alt template. Missing or blank alt on a descriptive image still stores the
filename fallback; decorative media stores empty alt text.

For an unknown stat, check the id's spelling. If a registered ruleset provides it, the diagnostic
names that ruleset and shows how to select it in `story.talewright.yaml`. For example:

```yaml
game:
  ruleset: rpg
```

If `ruleset` is already a mapping, set `base: rpg` inside it instead, preserving its other entries.
Replace `rpg` with the registered name shown in the diagnostic for a C#-registered ruleset. If the
base defines the stat but `ruleset.disable` removed it, remove that id from `disable` or re-declare
it under `game.ruleset.stats`. To define your own stat, use a `ruleset` mapping with a `stats` list:

```yaml
game:
  ruleset:
    stats:
      - { id: nerve, name: Nerve }
```

Giving a character a value does not declare the stat. See the complete
[custom skill recipe](../guide/authoring-recipes.md#add-a-skill-for-your-setting).

## TW3xxx: story structure

| Code | Meaning | Usual fix |
|---|---|---|
| TW3001 | Text before the first scene, or no `.tale` files at all. | Start each file with `=== scene.id`. |
| TW3002 | Dead end: a scene with no way out. | Add choices, `-> target` or `-> END`. |
| TW3003 | A choice or choice-check outcome has no explicit target. | Add `-> target` or `-> END` to that choice/outcome. Scene diverts are not fallbacks. Also appears as a side effect of TW2002. |
| TW3005 | The ruleset has no skill-check rule. This only happens with a ruleset registered from C#; the built-in `none` and `rpg` rulesets both have one. | Add a check rule to the C# ruleset, use a built-in ruleset, or remove the checks. |
| TW3007 | The `start` scene doesn't exist. | Fix `game.start:` in `story.talewright.yaml`. |
| ⚠ TW3008 | A hub has no scenes with its tags. | Tag some scenes, or fix the hub's tag. |
| ⚠ TW3009 | A scene can never be reached. | Link to it, or remove it. Only shown once there are no errors. |
| TW3010 | Two scenes, fragments or partials have the same id. | Rename one. The message says where the first declaration is. |
| TW3011 | A non-choice step follows the scene's first choice, including inside another condition branch, or appears in a loop that contains choices. | Move prose, images, effects, diverts and checks before the final choice block. A loop with choices may contain only choices and conditions whose branches contain only choices. |
| ⚠ TW3012 | A line cannot run because an earlier step always leaves its block. | Move the line before the exit, make the exit conditional, or remove the unreachable line. |
| TW3014 | A scene ID matches a character ID. | Rename either the scene or the character; these IDs must be distinct. |
| ⚠ TW3015 | A fragment has no valid reference anywhere in the story. | Insert it with `{fragment id}`, or remove the unused declaration. |
| ⚠ TW3016 | A partial has no valid use anywhere in the story. | Insert it with `{partial id}` on its own line, or remove the unused declaration. |
| ⚠ TW3017 | A scene has `@hub-effect` but no `@tags`, so it can't be offered by a hub. | Put `@hub-effect` and matching `@tags` on the offered scene, or remove the effect. |

Validation does not predict which choice requirements or hub offers will be available during play.
If play reaches a scene where none is, the reader sees a "The story cannot continue" note and the
story ends there.

## TW4xxx: `story.talewright.yaml`

| Code | Meaning | Usual fix |
|---|---|---|
| TW4001 | Invalid YAML. | Check indentation (spaces, not tabs) and colons. |
| TW4002 | Something required is missing: `story.talewright.yaml` itself, `game.id`, `game.title`, `game.start`, the `player` character, a character's `first-name`, custom pronoun `agreement`, a stat's `id`, or a trigger's `id`/`when`/`do`. | Add it. Custom pronoun sets require `agreement: singular` or `agreement: plural`. |
| TW4003 | A value is invalid, e.g. not a number, out of range, or not allowed here. Includes unsupported Talemark versions, invalid identifiers, reserved item property names, malformed item-variable initializers, invalid item grammar, malformed trigger `do` mappings, and wrong-category governing-attribute links. | Read the message for allowed values. Rename a custom item property named `count`, which is reserved for held quantity. Use `item:<id>` for a declared item variable, or quote it for text. Omit `game.talemark` or use the plain integer `2`; see [language versions](../guide/language-versions.md) for retiring version 1. Item `name-agreement` must be `singular` or `plural`, and `uncountable` must be `true` or `false`. Trigger `do` mappings need `effect`, `divert`, or both. `governing-attribute` belongs only to `category: skill` and must target `category: attribute`. |
| TW4004 | Unknown ruleset. | Use `rpg`, or a ruleset your C# story project registers. |
| TW4005 | Unknown stat or item in `story.talewright.yaml`, including an item-variable initializer, or an unknown/disabled `governing-attribute` target. | Fix the spelling, enable the stat's registered ruleset, or declare it under `game.ruleset.stats` / `items`. If `ruleset.disable` names a stat missing from the base, select the ruleset that provides it or remove that entry. Governing attributes must resolve to enabled attributes after `disable` and all stat declarations. |
| TW4006 | Unknown or non-scalar configuration key. | Correct or remove the key; the message lists the expected keys. |
| TW4007 | A declaration identity is repeated, two triggers have the same id, or more than one configuration file declares `triggers:`, `theme:`, or `scripts:`. | Remove or rename the duplicate; keep one authored trigger list, one `theme:` section, and one `scripts:` list. Cross-file conflicts name both sources. |
| TW4008 | A `theme.stylesheets` entry is empty, unsafe, duplicated, missing from the story, or does not end in `.css`. | Use a unique, existing story-relative `.css` path with `/` separators; don't use URLs, absolute paths, `..`, queries, or fragments. Paths are case-sensitive. |
| TW4009 | A custom item key is close to an engine setting (hint). | Correct the key if you meant the engine setting; otherwise keep it as a custom property. |
| TW4010 | A `scripts` entry is empty, unsafe, duplicated, missing from the story, or does not end in `.js`. | Use a unique, existing story-relative `.js` path with `/` separators; `.mjs` is not supported. Don't use URLs, absolute paths, `..`, queries, or fragments. Paths are case-sensitive. The compiler validates but never executes the module. |

## Lint rule codes

Lint rules use stable `TWL` IDs, separate from compiler diagnostic codes. They run on shared source-aware
analysis and do not replace or duplicate compiler diagnostics. Their severities and per-file suppressions
are configured in the optional story-root `talewright.lint.json`; see the [`lint` CLI reference](cli.md#lint).
The naming rules are off by default because naming style is your choice; enable them in that file or
with `--rule`.

| Code | Meaning | Usual fix |
|---|---|---|
| TWL001 | A scene ID is not lowercase kebab-case, optionally grouped with dots. | Use lowercase words separated by hyphens, and dots to group scenes (for example `ending.empty-handed`). |
| TWL002 | The manifest story ID is not lowercase kebab-case. | Use a short lowercase ID with words separated by hyphens (for example `night-ferry`). |

## Command-line codes

`talewright validate` and `talewright lint` use these for machine-readable invocation and operational
failures rather than story diagnostics. Human-facing command-line parsing errors use Spectre CLI's
helpful text without a diagnostic code. See the [CLI reference](cli.md#output-contract).

| Code | Meaning |
|---|---|
| TWCLI001 | Invalid command or options. |
| TWCLI002 | An input/output operation failed, an existing publish destination needs `--force` in noninteractive use, the destination changed during publication, or a required file, tool or desktop component is missing. |
| TWCLI003 | `talewright lint` configuration is invalid. |

## Editor and C# project messages

These messages concern editor integration and C# extensions. `TWLSP005` can also appear while
editing an ordinary `.tale` story.

The language server also writes the `TWLSP001`, `TWLSP002` and `TWLSP003` prefixes to stderr
for startup, background-request and analysis failures. These are log prefixes, not diagnostics
shown to the user, and are defined separately in `LanguageServerLogCodes`.

| Code | Meaning | Usual fix |
|---|---|---|
| TW5001 | A C# project uses custom story rules or features that the editor has not been told about. | Configure compiler options or export [authoring metadata](../developer/authoring-analysis.md#c-project-registrations). Editors do not automatically build or run C# project code. |
| TW5002 | The language server cannot analyze the story. | Check the reported error. Fix invalid metadata or inaccessible story files; if the problem persists, inspect the Talewright Language Server output. See [language-server configuration](../developer/language-server.md). |
| TWLSP004 | The language server cannot read or parse `talewright.lint.json`. | Fix the reported configuration error; live analysis continues with default rule settings until the file is valid. |
| TWLSP005 | The editor is showing the first 200 problems in a file and has hidden additional diagnostics. | Fix the displayed problems to reveal the rest, or use CLI validation or lint for the uncapped results. |
