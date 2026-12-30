# Talemark syntax reference

A story is a **folder** containing one `story.talewright.yaml`, optional supporting `*.talewright.yaml` files
in subfolders, and any number of `*.tale` files.
**Talemark** is the story-authoring language that powers Talewright stories, written in `.tale` files.
It lets you mix prose with bold and italic formatting, dialogue, choices and story rules. Backticks
are ordinary text.
YAML manifest is a separate settings file for the story's characters and world; it is not Talemark
source. Talemark is not Markdown: it has its own small
[reader-text grammar](talemark-operators.md#reader-text-grammar) for escapes, bold and italic, and a
`.tale` file is not a general Markdown document.

New to Talewright? Start with the [author guide](../guide/README.md). The examples below are a quick
start; the rest of this page is the full reference. You can use the examples as patterns and look up
individual features when you need them.

## Quick start: the shape of a story

A story uses two kinds of files:

- `story.talewright.yaml` is the settings file (also called the **manifest**). It gives your story a
  title, tells Talewright which scene to start with, and names the player character.
- A `.tale` file holds the scenes: the words, dialogue and choices the player sees.

For example, the manifest can start like this:

```yaml
game:
  id: my-story
  title: My Story
  version: 0.1.0
  start: crossroads
characters:
  player:
    first-name: Alex
```

Create a `.tale` file beside the manifest, then write a scene like this:

```tale
=== crossroads
@title The Crossroads

Two paths leave the village.

* [Take the forest path] -> forest
* [Go home] -> END

=== forest
@title The Forest

The trees close behind you.

-> END
```

`=== crossroads` starts a **scene** (one part or place in your story); its name is the scene ID.
`@title` is the heading players see. `@choice-label` sets choice text independently, without adding
a heading; its value is reader text, so it can include substitutions and formatting. Write ordinary
story text on its own lines. A line beginning with `*` makes a **choice**; the words in brackets
are what players click, and `->` says where that choice goes. A bare `* -> scene` uses that scene's
`@choice-label` when present; `* -> END` still shows **Continue**.

To check or play your story without installing the desktop tools, zip its folder and open the zip in
the [web player](https://play.trytalewright.com/). For the full walkthrough, see
[Your first story](../guide/first-story.md).

## How to use this reference

The sections below cover all settings and Talemark features, including optional advanced features.
If you are writing a straightforward story, you can start with the example above and the
[writing guide](../guide/writing-stories.md). You do not need hubs, custom C# rules, or every setting
in this reference to write or share a story.

The whole story is checked when it loads. Mistakes are reported with a file name, line and column,
plus an [error code](diagnostics.md), so you can fix them before playing. C# story projects are an
optional developer feature; see [C# extensions](../developer/csharp-extensions.md).

## Compatibility

Talemark and the engine are versioned together. Talewright is still in early preview, so the
story format can change between releases until 1.0.0-preview.1 ships.

Starting with 1.0.0-preview.1, Talemark syntax, story files and saves will keep working in later 1.x
releases. Syntax will be changed or removed only to fix a severe defect, such as a security or
data-loss bug, with advance notice, an error that shows the replacement, and a migration note. New
syntax may arrive in any release, but only if existing stories compile the same way: syntax that
reserves a character or word existing prose may already use counts as a change, not an addition.

Identifiers are names for scenes, characters, items and other story parts. Use letters, numbers,
underscores, and single dots or hyphens between words; start with a letter or underscore. For example,
`temple.entrance` and `hidden-door` are valid names. A dot groups words in a name; it does not mean
"look inside" another value.
Scene IDs cannot match character IDs, and `scene` is reserved for the current-scene visit-count
reference. `inventory` is reserved as an item ID because it names the inventory in
`player:inventory:rope`, `player:inventory:rope:count` and
`player:inventory:rope:sharpness`.
Lowercase hyphenated words (kebab-case) are a style recommendation, not a parser restriction.
The naming lint rules TWL001/TWL002 check that style only if you enable them; they do not make an
otherwise valid name illegal.

The [glossary](glossary.md) defines the terms used throughout these docs.
The [Talemark operator registry](talemark-operators.md) is a deeper technical reference for symbols,
calculation order and quoting rules. Most authors will not need it for a first story.

---

## 1. `story.talewright.yaml`

The root manifest owns `game:`. Supporting configuration files may declare `characters`, `items`,
`factions`, `flags`, and numeric or text `vars`, using the same section shapes as the root.
Each declaration kind has one story-wide namespace: paths do not assign scope, ownership, or precedence.
All declarations are collected before references resolve, so a character can use an item declared
in a different file. The required `player` character may also be in a supporting file.

Configuration filenames end in case-sensitive `.talewright.yaml`; unrelated YAML and `.yml` files
are ignored. No additional configuration file is allowed beside the root manifest.
The basename `story.talewright.yaml` is reserved for that single root manifest;
using it in a subfolder is an error, not a nested story.
Reserve the `.talewright.yaml` ending for story configuration rather than unrelated tool files.
For practical layouts, see [Organizing your story](../guide/organizing-your-story.md).
Supporting files cannot contain `game:`. Duplicate identities are errors naming both sources;
there are no includes, overrides, or filename ordering rules. Only one file may declare `triggers:`,
and its list runs in authored order. **Trigger order affects behavior**; keep the list in the root
manifest unless there is a specific reason to move it. Each configuration file contains one YAML mapping document.
Folder, ZIP, embedded, and published stories use the same inputs.

Only one file may declare `theme:`. Its `stylesheets:` list contains existing, story-relative `.css`
paths in the order to use; URLs, absolute paths and traversal are invalid. The compiler records and
validates the list. Folder, ZIP, embedded and published stories and the Author Debugger load
these stylesheets in order. See [Styling the player](../guide/organizing-your-story.md#styling-the-player)
for supported `url()` and `@import` references inside CSS.

Only one file may declare `scripts:`. Its list contains existing, story-relative `.js` ES module paths
in the order to mount; `.mjs`, URLs, absolute paths and traversal are invalid. The compiler records
and validates the list but never executes the modules. Script execution and publish packaging are
separate features.

Moving declarations preserves their meaning, but paths and text remain part of the source fingerprint.
Reorganization is a source change, not a guarantee of compatibility with existing saves.
The debugger can continue an active run after compatible additions to state declarations. Removing
a variable, flag, stat, item or faction, or changing a variable's type, drops that declaration's old
state; other configuration changes may require an explicit restart. See
[editing while you test](../guide/testing-your-story.md#editing-while-you-test).

```yaml
game:
  id: lost-relic # unique; kebab-case is the recommended style
  title: The Lost Relic
  version: 0.1.0
  start: camp.arrival # first scene id
  randomness: checks-only # off | checks-only (default)
  seed: 1234 # optional; omitted = random per playthrough
  undo: true # default; false hides Back/Forward without disabling saves
  autosave: true # default; false stops new automatic recovery writes
  character-sheet: # optional; false hides the sheet, mappings control sections
    stats:
      shown: true # default; false hides the entire stats section
      str: flag:interview.str-known # true, false, or a condition
      wis: false # hidden until its rule becomes true
    inventory: true
    standing: true
  ruleset: # optional; omitted = no stats or levelling (skill checks work on declared stats)
    base: rpg # turns on the built-in RPG stats and levelling
    disable: [cha] # remove stats from the base ruleset
    stats: # add stats
      - id: courage
        name: Courage
        category: attribute # attribute | skill | resource | progression | custom
        min: 0
        max: 10
        default: 0

characters:
  player: # the id "player" is required
    first-name: Mara
    last-name: Burns
    pronouns: she # she | he | they | it, or a custom set (see below)
    stats: { dex: 14, athletics: 2 }
    inventory: [rope, torch] # or { torch: 3 }; quantities are nonnegative (0 means not held)
  guide:
    first-name: Tomas
    pronouns: he

factions:
  explorers-guild: { name: "Explorers' Guild", standing: 0 }

items:
  rope:
    name: coil of rope
    weight: 1
    material: hemp
    magical: false
  relic: { name: Relic of Ysh, modifiers: { wis: 2 } } # held items modify stats
  ebon-hawk: { name: the Ebon Hawk, stowable: false }

flags: [door-open, interview.str-known] # optional; flags/vars can also be auto-declared by effects
vars:
  torches-lit: 0
  weather: "sunny"

triggers:
  - id: guild-turns
    when: faction:explorers-guild:tier <= hostile
    do: set flag:guild-hostile
    once: true
```

Items may declare additional flat custom properties alongside engine settings such as `name` and
`modifiers`. Custom property values are booleans, numbers or text scalars; lists, mappings, null
and empty values are invalid. Numeric properties retain exact decimals. Quoted YAML scalars are text, including numeric- or boolean-looking values.
The custom property name `count` is reserved for the quantity a character holds. Use a different
name for your own property.

Set `stowable: false` to hide an owned item from the character sheet's inventory list. It defaults
to `true` and affects display only: counts, `has`, `give`, `take`, and held-item modifiers still
work normally. If a character holds only non-stowable items, the inventory section is hidden.

`do` may stay a scalar effect string or be a mapping with `effect`, `divert`, or both. A redirect
target is a scene ID or `END`; if both keys are present, effects run before the redirect regardless
of YAML key order. Triggers are checked sequentially in authored order after each complete effect
batch, and the last redirect requested during settlement overrides the interrupted scene or choice
continuation.

List-form flags start as false. Use a mapping to set their starting values:
`flags: { door-open: false, guide-trusts-you: true }`. A flag declared by an effect
without a manifest entry also starts as false.

RPG stats are opt-in. Without `game.ruleset`, a story uses the `none` ruleset:
no stats and no levelling, but faction tiers work and `skill-check` works on
any stat the story declares (see [skill checks](#6-skill-checks)).
`ruleset: rpg` is shorthand for `ruleset: { base: rpg }` and turns on the
built-in d20-style stats and levelling. A `ruleset` mapping without `base`
declares only its own `stats` on top of `none`. An unknown ruleset name is an
error (TW4004) that lists the available rulesets.

`resource` stats retain exact fractional values, including their bounds,
starting values and held-item modifiers. For example, `~ player:hp -= 7 * (1 - .25)`
reduces 20 HP to 14.75. Other stat changes round each incoming amount to the nearest
whole number, with halves away from zero; the ruleset's level stat stays whole even if
declared as a resource. A resource used in a check is rounded only
for that check. Character creation's selectable stat lists remain whole numbers.

Repeated multiplication of a resource keeps exact fractions. For example, a recurring
`~ player:hp *= .99` removes 1% of the current HP each turn, and can grow increasingly
precise fractions and retain their history in state and event data. Fixed damage is
simpler and predictable, limited-duration damage can remain active only while a
condition lasts, and staged damage applies whole damage bands. These alternatives have
different gameplay consequences and are not mathematically interchangeable.

Manifest booleans use `true` or `false`; quoted `'true'` and `"false"` are also
accepted. Values such as `yes`, `no`, `1`, or `sometimes` produce TW4003.
This applies to `game.undo`, `game.autosave`, `game.character-sheet`,
`game.character-sheet.stats.shown`, `game.character-sheet.inventory`,
`game.character-sheet.standing`, `game.creation.name`, item `uncountable`, `divisible` and `stowable`, and
trigger `once`.

`game.character-sheet` controls what the player's character sheet shows. By
default each section appears when the story declares something for it: stats
when the ruleset has stats, inventory when the story declares items (unless
only non-stowable items are held), and
standing when it declares factions. `character-sheet: false` hides the whole
sheet, and the story text takes the full width. A mapping hides only the
sections set to `false`: `character-sheet: { inventory: false, standing: false }`.
`inventory` and `standing` remain booleans. `stats` must be a mapping; the old
scalar `stats: true` and `stats: false` forms are invalid. Unlisted stat IDs are
shown by default. Give a stat `true`, `false`, or a Talemark condition to reveal
it when that condition becomes true:

```yaml
game:
  character-sheet:
    stats:
      shown: true
      str: flag:interview.str-known
      dex: player:dex >= 10
      fear: false
    inventory: true
    standing: true
```

`shown` is a reserved boolean property for the whole stats section and defaults
to `true`; `shown: false` hides every stat regardless of per-stat rules. Stat
conditions use the same boolean expressions as trigger conditions; skill checks
are not allowed. They are re-evaluated against current state whenever visibility
is queried. Unknown or disabled stat IDs and invalid conditions produce compiler
diagnostics. Hiding a stat is presentation only: it still works in conditions,
effects, skill checks and item modifiers. Generated stat notes and inspection
disclosures are suppressed while the stat is hidden; authored prose is unchanged.
Character creation checks visibility against the initial world state and the
playthrough's seed before applying selections or presets. Hidden stats are omitted from direct selection,
but their preset values still apply.

Optional mappings and lists may be omitted. Where empty containers are allowed,
write `{}` or `[]` explicitly. YAML null values (`null`, `~`, or a key with no
value or nested content) are not empty containers and produce TW4003.

Faction entries must be objects, unlike the shorthand allowed for items:
`guild: {}` is valid and defaults the name to `guild` and standing to `0`;
`guild: Explorers Guild` is invalid.

Unknown configuration keys are errors (TW4006) in both the root manifest and
supporting files. The bundled editor schema also rejects unknown keys.

For a complete custom skill declaration, character value and check, see
[Add a skill for your setting](../guide/authoring-recipes.md#add-a-skill-for-your-setting).

Every stat declared with `category: skill`, including a replacement for a built-in
skill, may set optional `governing-attribute: attribute-id`. Its target must resolve to an enabled
`category: attribute` stat after `disable` and all stat declarations/replacements.
Declaration order does not matter. Unknown, disabled or non-attribute targets are
errors, as is using the key on any category other than `skill` (the default
category is `custom`).

For RPG checks, the total is **die roll + skill value +
floor((governing attribute score - 10) / 2)**. Scores and skill values include
effective modifiers such as held items. An unlinked skill uses only its skill
value; omitting the key on a replacement stat leaves that replacement unlinked.
This does not change the RPG formula or allow multiple governing attributes.
With `randomness: off`, the die result is 10.

Custom pronoun set:

```yaml
pronouns:
  {
    subject: xe,
    object: xem,
    possessive-pronoun: { determiner: xyr, independent: xyrs },
    reflexive: xemself,
    agreement: singular,
  }
```

Custom pronoun sets must declare `agreement: singular` or `agreement: plural`.
Built-ins supply this: `she`, `he` and `it` use singular agreement; `they` uses
plural agreement, including when referring to one person ("they are").
Omitted `pronouns` defaults to built-in `they`.

Character `name-agreement: singular|plural` describes the displayed name, independently
of pronoun agreement. It defaults to `singular` and controls name possessives:
`the pack` is singular (`the pack's`), while `the goblins` is plural (`the goblins'`).
For example, `characters: { goblins: { first-name: the goblins, name-agreement: plural, pronouns: they } }`
declares a plural displayed name. A person named Burns using `they` still has a
singular displayed name, rendering `{player:last-name#possessive}` as `Burns's`.
Pronoun possessives use the declared forms (`their` / `theirs`), not name grammar.

Neither field says how many people a character represents. Singular-agreement
pronouns can describe one or more people; plural agreement is not a population
count. Group identity and composition are not modeled by these settings.

There is no `plural` key on pronoun sets or characters; it is reported as an error. Use
`agreement` on the pronoun set and `name-agreement` on the character, choosing each for its
grammar rather than how many people the character represents.

### Optional character creation

Without `creation`, the authored protagonist starts unchanged. With it, the shared
player requires a legal selection before play. The `player` declaration remains
required and provides identity, inventory and other stat defaults.

```yaml
game:
  creation:
    name: true
    pronouns: [they, she, he]
    stats:
      str: [8, 12, 16]
    presets:
      explorer:
        label: Explorer
        stats: {str: 12, hp: 15}
      scholar:
        label: Scholar
        stats: {str: 8, hp: 10}
```

All fields are optional. The first listed pronoun and preset are the defaults.

| Field | Rules |
|---|---|
| `name: true` | Players may edit first and last names (trimmed, at most 80 characters each, first name required, no control characters). Fields start with the authored `player` names; **Use default name** restores them. |
| `pronouns` | Distinct built-in keywords. Omit to keep an authored custom pronoun set. |
| `stats` | Up to 32 stats, each with 1–100 distinct whole-number options within the ruleset's bounds. |
| `presets` | Up to 16. Each sets starting stats within ruleset bounds; values for selectable stats must be listed options. |

**Starting values.** For each selectable stat, the default is the preset's value if the preset sets one,
otherwise the authored `player` value. If that isn't a listed option, or neither exists, the first option
is used. An explicit `0` counts as a value. The player's own picks override the preset.

**During play.** Creation happens before the first scene and is replayed identically by Back, Forward
and loading. Saves keep the created character, and Restart keeps it too. Reopening the story from the
library asks again; loading a save then switches to the saved character.

Not included: point-buy, class designers or race systems.

## 2. Scenes

```tale
=== temple.entrance
@title The Sealed Door
@requires player:dex >= 12 or player has rope
@tags temple
@priority 10
@once

Prose paragraph with **strong**, *emphasis* and literal `backticks`.
{player:first-name#possessive} torch gutters as cold air spills out.

> guide: Careful, {player:first-name}. Nobody has opened this in a thousand years.

~ var:torches-lit += 1

* [Read the glyphs] (requires player:int >= 12) -> temple.glyphs
* [Shove the door] { faction:explorers-guild:standing -= 5 } -> temple.hall
```

For a hub scene that should remain visible while unavailable, add `, shown` to its requirement.
Optional double-quoted reader text replaces the scene title only while that requirement is false:

```tale
@requires player:dex >= 12, shown "You need more strength or a rope."
```

| Element                                            | Meaning                                                                                        |
| -------------------------------------------------- | ---------------------------------------------------------------------------------------------- |
| `=== id`                                           | Starts a scene. IDs use the shared identifier rules; dots may group words, as in `camp.arrival`. |
| `@fragment [a, b]`                                | Declares a reusable, read-only passage instead of a scene. Optional tags use the same comma-separated form as `@tags`; fragments do not provide hub offers. Fragments cannot contain effects, choices, diverts or skill checks. Insert one with `{fragment id}` in reader text. |
| `@partial [a, b]`                                 | Declares a reusable passage that may apply effects, instead of a scene. Tags work as for `@fragment`. Partials cannot contain choices, diverts, skill checks or partial uses. Insert one with `{partial id}` on its own line. |
| `@title text`                                      | Scene heading; fallback text for hub choices without `@choice-label`.                           |
| `@choice-label text`                               | Reader text for hub choices and bare `* -> scene` choices targeting this scene. Does not add a heading; otherwise hub choices fall back to `@title`, then the scene ID, and bare choices show **Continue**. |
| `@hub-effect effects`                             | Semicolon-separated effects on an offered scene. They run as one batch only when the player selects that scene's generated hub choice, not for authored choices or diverts. A scene without `@tags` produces a warning. Example: `@hub-effect var:leads += 1; set flag:witness-questioned`. |
| `@continues`                                       | Add this scene's text to the previous passage, without a heading or section break.              |
| `@clear`                                           | Start this scene on a cleared play screen; earlier passages remain in History and saves.        |
| `@requires expr[, shown ["reader text"]]`          | A rule that decides whether a scene is available when using a hub. Without `shown`, a false requirement hides the scene. The optional reader text replaces the normal choice text while unavailable. A skill-check expression may include its own `, hidden` modifier before this optional `shown` suffix. |
| `@tags a, b`                                       | Tags for hubs.                                                                                 |
| `@priority n`                                      | Higher priorities sort first among hub choices. Written choices have priority 0; generated scenes default to 0. |
| `@once`                                            | A scene offered by a hub disappears after the player visits it once.                          |
| `@hub tag`                                         | At this scene, offer each available scene with the tag as a choice.                            |
| `@hub a and b [and c…]`                            | Offer scenes that have every listed tag.                                                      |
| `@hub a or b [or c…]`                              | Offer scenes that have at least one listed tag.                                               |
| `@hub-limit N`                                    | Cap generated hub choices at positive integer N; written choices do not count toward the limit. Requires `@hub`. |
| blank-line separated text                          | Paragraphs (bold and italic formatting).                                                       |
| `> who: text`                                      | Speaker line; `who` must be a character id.                                                    |
| `{fragment id}`                                    | Insert a fragment into reader text. Multiple blocks can be inserted directly in a prose paragraph; inline-only slots accept empty or single-paragraph text. |
| `{partial id}`                                     | On its own line in a scene, insert a partial's text and effects at that point.                  |
| `{image("path", "alt text")}`                      | Image media in any narrative-template context; alt text is optional. Append `#decorative` only when the image is purely decorative and has no descriptive alt text. |
| `~ effect`                                         | Effect batch applied when this line is reached.                                               |
| `* [label] (requires expr[, shown ["reader text"]]) { effects } -> target` | Choice. `(requires…)` and `{effects}` are optional. Hidden when `requires` is false unless `shown` is present; its optional reader text replaces the label while unavailable. A skill-check expression may include `, hidden` before the optional `shown` suffix. |
| `* -> target`                                      | Interactive, textless choice; uses the destination's `@choice-label` when present, otherwise **Continue**. `* -> END` always shows **Continue**. It only supports a divert. |
| `-> target`                                        | Leave now; later lines do not run. A scene destination is entered automatically; `-> END` shows the final frame. An entry-check outcome targeting a scene still pauses for **Continue**. |
| `{if expr}` / `{else}` / `{/if}`                   | Conditionals — on their own lines (block) or inside a paragraph (inline).                      |
| `{for name in player:inventory}` / `{/for}`       | Repeat a block once for each held inventory group, on their own lines.                         |
| `{for name in N}` / `{/for}`                     | Repeat a block with a read-only pass number, starting at 1.                                    |

Hub selectors use one operator throughout: `and` requires every tag, and `or` requires at least one. Do not mix
them or use either word as a tag name.

Metadata lines are only recognized directly after the `===` header. Lines starting with `//` are comments.

Insert a reusable passage directly in a prose paragraph:

```tale
=== start
You reach {fragment shared.street} before dusk.
-> END

=== shared.street
@fragment city, street
a cobbled lane.

The lamps come on
```

This reads as two paragraphs: “You reach a cobbled lane.” and “The lamps come on before dusk.”
The text before and after the use joins the fragment's first and last paragraphs, respectively.
If either end is speech or a block condition instead of a paragraph, the text on that side stays in
its own paragraph. Blocks keep their order, and Talewright does not add spaces or punctuation.
Consecutive fragments keep their own paragraph boundaries. Text between the uses joins the preceding
fragment's last paragraph if it has one. Nested uses follow the same rules.

In labels, image alt text, speech, styled text and inline `{if}` branches, insert only an empty or
single-paragraph fragment. A fragment used in image alt text must not introduce images or formatting.
Expression strings and quoted `#one-many` arguments can also insert a fragment whose body is empty or
one single-line paragraph of plain text and substitutions, including nested fragments; see
[expression strings](#fragments-in-expression-strings).

Fragment and scene IDs share one namespace. A fragment may be empty and cannot have other metadata.
Its read-only text may use substitutions and conditions. Insertion does not enter a scene;
`scene:player:visits` uses the containing scene. Uses can repeat or nest up to 64 fragments deep,
counting prose and expression-string uses in the same chain together.
Cycles are errors even in unused fragments. A fragment with no valid reference anywhere in the story
receives an unused warning.
To write literal prose beginning with `@fragment`, escape the marker as `\@fragment`.

A partial is like a fragment but may also apply effects, including inside block `{if}` conditions:

```tale
=== shared.toll
@partial city
You pay the toll.
~ var:coins -= 1
```

Insert a partial with `{partial id}` alone on its own line in a scene, including inside a block
condition:

```tale
=== gate
You reach the toll gate.
{partial shared.toll}
-> city
```

The partial's text, conditions and effects run at that line, in order, as if written in the scene.
Uses resolve across files and may repeat. `scene:player:visits` uses the containing scene. A partial
may insert fragments, but neither fragments nor partials can use partials. A use inside a paragraph,
speech or choice label is an error. Inserted lines get the same ordering and unreachable-line checks
as the rest of the scene. A partial with no valid use anywhere in the story receives an unused warning.

Partial effects settle triggers like any other effect line. If a trigger diverts, the containing scene
stops there: the rest of the partial and the lines after the use do not run.

Partials share the same namespace and metadata rules as fragments, and are never scenes. A declaration
cannot be both a fragment and a partial. Escape `\@partial` to write it as prose.

**Branching conversations.** Mark reply scenes with `@continues` to keep a branching exchange together.
The selected choice still appears as the player's line, and every visited scene remains a separate history
step. A continued scene cannot also use `@title` or `@clear`.

**Clearing the play screen.** Mark a scene with `@clear` to hide earlier passages from the play screen.
Those passages remain in History and in saves. Back restores the earlier screen, and Forward or loading a
save rebuilds the screen from the recorded passages.

```tale
=== interview
@title Interview
> guide: What brings you here?
* [I need a job.] -> work
* [I need shelter.] -> shelter

=== work
@continues
> guide: What can you do?
* [I can mend boats.] -> next

=== next
@continues
> guide: We can use that.
* [Thank you.] -> END
```

**Scenes run top to bottom.** Each line sees the state produced by the lines above it, never by
lines below it. Prose and substitutions render when reached. For example:

```tale
=== drawer
{if not flag:searched}
The drawer is still full.
~ set flag:searched
~ give player coin
You take the coin.
{/if}
* [Leave] -> hall
```

The block condition is decided once. Setting `searched` inside the block does not skip its remaining
lines. Change notes such as "Gained:" appear at the effect line, between the surrounding prose.

**Where a scene goes next.** Every choice, including each outcome of a choice skill check, needs
its own `-> target` or `-> END`. Choices are the scene's final block: after the first choice, only
more choices, conditions containing only choices, comments and blank lines are allowed. Choice
requirements and enclosing conditions are evaluated when reached; choice effects run when chosen.

Each choice can have at most one requirement and one effect block, in either order. Both must
come before its divert or `skill-check`. Write a choice requirement as `(requires expression)`,
with whitespace between `requires` and the expression. Writing `(requires: expression)` with a
colon reports TW1011 with a replacement suggestion. An unclosed label reports TW1011 at its opening
`[`. When there is one clear clause boundary, the diagnostic may suggest where to insert `]`.
Append `, shown` to a requirement to keep the choice visible while unavailable. Optionally add
double-quoted reader text to replace the label only while unavailable; it supports substitutions,
`{if}`, formatting and reader-text escapes. `shown ""` is allowed but warns that the choice will
have no text. Without `shown`, a false requirement continues to hide the choice.

Omit a choice's label to show **Continue**, including alongside other choices. This shorthand only
supports a divert; put a conditional textless choice inside a block `{if}`, or add a label to use
`(requires …)` or `{effects}`:

```tale
* [Open the door] (requires flag:ready) -> hall
{if flag:ready}
* -> garden
{/if}
* [Continue] (requires flag:ready) { set flag:left } -> garden
* -> END
```

An omitted label needs an explicit `->` destination and cannot be used with a choice requirement,
effects or skill check. An explicitly empty `[]` is not the textless shortcut. **Continue** is
currently English for textless choices and skill-check result pauses.

A scene-level `->` leaves immediately and automatically enters its destination, keeping each scene's
already-rendered prose in order (or showing the final frame for `-> END`). Diverts inside a reached
condition work the same way. An entry-check outcome targeting a scene still pauses for **Continue**;
an outcome targeting `END` finishes in that frame. Choice checks follow their selected outcomes without
an extra pause, and explicit choices remain interactive. Put conditional early exits **before** the choices:

```tale
{if faction:gang:standing <= -31}
-> the-gang-hates-you
{/if}
* [Ask for work] -> gang.work
* [Leave] -> street
```

There is no implicit fallback or gather. A scene without a possible choice, divert or hub is a dead end.
If play reaches a scene whose choice requirements all fail and whose hub offers nothing, the story shows
"The story cannot continue" and ends. Validation does not predict which requirements will hold.

**Advanced: hub selection.** A scene may have only one `@hub` and one
`@hub-limit`. A hub filters generated choices by tags, self-exclusion and `@once`, then selects them in
priority order. It evaluates requirements only until the generated-choice limit is filled;
lower-priority candidates are not evaluated. Multiple matching tags never duplicate a choice.
Written choices are never capped. Once selected, written and generated choices are combined in descending
priority order. Written choices have priority 0; generated scenes use their `@priority`, defaulting to
0. At equal priority, written choices stay in authored order before generated choices, which stay in
scene declaration order. Give a hub an explicit exit choice; a scene-level `->` leaves immediately
instead of offering the hub. These details matter when building a story around hubs; you can skip them
when using direct choices.

For exact selection behavior: tags must be distinct and nonempty; the hub scene itself is never
offered. Among generated choices, higher `@priority` scenes come first, with ties kept in declaration
order. The limit applies only to generated hub choices, not choices written directly in the scene.
Shown-but-unavailable storylets remain eligible for leftover slots after available choices, which take
precedence for the generated limit. Because selection is lazy, a check-dependent requirement below
the cutoff never rolls. When checking whether a scene can ever be reached, Talewright considers all
matching tag scenes, even if the current limit would hide some; their requirements may change later.

**Conditional structure.** A block `{if}` selects one branch once, when reached. Its nested steps run in
order without retesting that condition. Inline conditions are evaluated when their prose line renders.
Block and inline conditions each allow 64 nested `{if}` levels; expressions allow 256 nested groups,
prefix operators, and numeric modifiers combined. Formatting spans allow 64 nested levels.
Exceeding any limit reports TW1016.
Several conditional diverts may precede the choices; the first reached divert ends execution.

### Loops

Use a block loop to repeat lines for each held group in a character's inventory:

```tale
=== camp
You unpack your bag by the fire.
{for gear in player:inventory}
You lay out {gear#a}{if gear:wet}, still dripping{/if}.
{/for}
-> night
```

The loop visits groups in the order of their item declarations under `items:`; groups of each item are
visited front to back. A divisible item is one group, so it gets one pass. An empty inventory runs no
passes. Talemark fixes the pass list when the loop starts: giving, taking or changing items in the body
does not add, remove or reorder passes. A divert ends the loop immediately, including a redirect from a
trigger or skill-check outcome.

Inside the loop, `gear` refers to the current group of held copies. It works like an
[item variable](#remember-an-item), but the name is only available in the loop body as written.
The editor offers the loop name and its properties while you edit inside the loop.
Partials and fragments inserted there cannot read `gear` directly. To share the current group,
write `~ var:current = gear` before the insertion and use `{var:current}` in the inserted passage.
This sets a story variable; it is not local to the loop.

| To… | Write |
| --- | --- |
| Show its name | `{gear}` or `{gear:name}` |
| Use its article or singular/plural grammar | `{gear#a}`, `{gear#the}`, or `{gear#one-many("it", "them")}` |
| Read a property in text or a condition | `{gear:wet}` or `{if gear:uses > 0}` |
| Change a property | `~ gear:uses -= 1` |
| Check which item it is | `{if gear == rope}` |
| Check if it is still held | `{if player has gear}` |
| Give or take an item | `~ give player gear` or `~ take player gear` |
| Read the group's quantity | `{player:inventory:gear:count}` |
| Remember the group for later | `~ var:chosen = gear` |

If your loop name is `fragment`, `partial`, or `else`, use `:name` to display it in prose or
quoted text (for example, `{fragment:name}`). Use the bare name to store the group:
`~ var:chosen = fragment`.

Changing a property may split off a copy. The loop name still refers to the group with the
original name and properties. For example, if `~ gear:wet = false` changes the last matching copy,
later reads through `gear` in that pass find nothing. The same applies if you take the last copy.

You can also repeat a block a fixed number of times:

```tale
=== flurry
@continues
~ var:attack-roll = skill-check player finesse
{for 10}
  {if not skill-check enemy defense dc var:attack-roll, hidden}
    ~ enemy:hp -= player:attack - (player:attack * enemy:defense)
  {/if}
{/for}
-> combat
```

For example, `{for 3}` repeats the body three times. The count can be any number expression,
such as `{for var:rounds}` or `{for player:hp + 1}`. It is evaluated once when the loop starts, so
changing a variable in the body does not change how many passes run. A count of zero or less skips
the body. A counted loop runs at most 10,000 passes. A literal fraction or a literal above 10,000
is a compile error. If an expression calculates a fraction, the loop is skipped and the Author
Debugger records `InvalidLoopCount`. If it calculates a whole number above 10,000, the loop runs
at most 10,000 passes and the debugger records `LoopPassLimit`. To see these decisions, filter by
the **Loop** decision kind in the Author Debugger's **Branches** tool.

To show the current round or do something on a particular pass, name the pass:

```tale
{for round in 3}
Round {round}.
{if round == 3}
The bell rings.
{/if}
{/for}
```

This prints `Round 1.`, `Round 2.`, `Round 3.`, then `The bell rings.` once.
The name is a read-only number. You can use it in conditions, calculations and effects such as
`~ var:last-round = round`. The entire expression after `in` is the count, as in
`{for round in var:rounds + 1}`.

As with an inventory loop, use a bare name that doesn't conflict with a reserved word or story
name. It is only available in the written body, not in the count expression, inserted partials or
fragments, or after `{/for}`. Each loop starts numbering at 1. A divert stops the remaining passes.
Counted loops cannot contain choices. The preview shows the count expression and walks the body
once, with a named pass set to 1.

An inventory loop can offer one choice per held group, in loop order. If a loop contains a choice,
its body may contain only choices and `{if}` blocks whose branches contain only choices and more
conditions; prose, effects, diverts and checks do not belong in that loop. Choices before and after
the loop keep their usual positions. Choice labels, requirements, `shown` text, effects and choice
skill checks use that pass's loop item, including when the player makes the choice after the loop
has finished.

```tale
=== crafting-item-1
What do you want to work on?
{for held in player:inventory}
* [{held#a}] { var:crafting-item-1 = held } -> crafting-item-2
{/for}
* [Never mind] -> workshop
```

An empty inventory offers no loop choices. If the scene then has no other choice or divert, the
usual "The story cannot continue" handling applies, so add a fallback choice when needed. Counted
loops still cannot contain choices, and loops cannot be nested.

Loops are available in Talemark 2, the only supported version. Talemark 1 is unsupported and fails
with migration guidance. An inventory loop can go through any declared character's inventory, for example
`{for gear in guide:inventory}`; an unknown character is TW2001. Put each loop
directive alone on its own line. A space or tab after `for` marks a loop header even when the header
is incomplete (`{for }`). Without that separator, `{for}` is a bare expression.

**Literal braces.** Write `\{` and `\}` for literal braces in prose. A line starting with `*` followed
by a space or `[` is a choice; `*emphasis*` at the start of a line is prose.

**Reader-text escapes.** A backslash before an ASCII punctuation or symbol character shows that
character literally. For example, `\* [Go] -> hall` is prose, not a choice. A backslash before a
letter, digit, space or non-ASCII character stays visible, as in `C:\stories` and `\—`.

**Reader text is not Markdown.** Talemark implements its own small
[reader-text grammar](talemark-operators.md#reader-text-grammar): word-boundary bold and italic,
inline constructs and ASCII punctuation escapes. Backticks are ordinary text. Italic may use
`_emphasis_` (recommended) or `*emphasis*`; bold may use `**strong**` (recommended) or `__strong__`.
Both alternatives remain supported. Unsupported Markdown-like
syntax, including links, entities, headings and lists, remains literal text.
This keeps Markdown-like punctuation from silently consuming your prose or changing its meaning.
The same rules apply to dialogue, choice labels and image alt text, with or without substitutions.

Each line break inside a paragraph renders as a line break. A line whose content renders empty,
such as an inline conditional whose condition is false, does not leave an empty line. A trailing
unpaired backslash reports TW1017; remove it. Disable hard-wrapping for prose and use your
editor's soft wrapping for display instead.

**Vertical spacing.** One blank line separates paragraphs or speech blocks. Each additional
consecutive blank line adds a visible line of space:

```tale
The door creaks open.


Nobody is there.

> guide: Did you hear that?
>
>
> We should leave.
```

In dialogue, the first bare `>` separates speech paragraphs; each additional consecutive bare
`>` adds a line of space. Spacers are hidden from assistive technology. Blank lines after a scene
header or metadata, at the end of a scene, before a choice or divert, and between choices do not
add space. Comments and effects do not count as text blocks; a single blank line around either
does not add space.

**Horizontal spacing.** Leading spaces and tabs and runs of spaces in prose and dialogue display as
written; trailing whitespace is removed. Directives may still be indented, and a whitespace-only line
is blank. In dialogue, one space immediately after the speaker's `:` or a continuation `>` is a
delimiter; any additional spaces or tabs are shown. If there is no space, a tab is shown too.
Text wraps to fit the player, with tabs at four-space stops.

```tale
=== start
  This line starts with two spaces.
> guide:   This line also starts with two spaces.
>  This continuation starts with one space.
-> END
```

## 3. Substitutions

`{value#modifier#modifier…}`

| Reference                                                                                   | Value                                     |
| ------------------------------------------------------------------------------------------- | ----------------------------------------- |
| `player:first-name`, `player:last-name`, `player:name`                                      | Names (`name` = first + last)             |
| `player:pronoun`                                                                            | Subject pronoun (`she`, `they`)           |
| `player:<stat>`                                                                             | Effective stat value (base + modifiers)   |
| `faction:<id>`                                                                              | Faction display name                      |
| `faction:<id>:standing`                                                                     | Player standing with the faction (number) |
| `faction:<id>:tier`                                                                         | Standing tier name (`friendly`, …)        |
| `faction:<id>:name`, `item:<id>`, `item:<id>:name`                                         | Display names                             |
| `item:<id>:<property>`                                                                      | A declared custom item property           |
| `character:inventory:item`, `character:inventory:item:name`                               | Front held group's display name; declared name when unheld |
| `character:inventory:item:<property>`                                                     | A declared property on the front held copy |
| `var:<id>`, `flag:<id>`                                                                     | Story variables / flags                   |

Every property separator is `:`. For example, use `faction:explorers-guild:standing` and
`faction:explorers-guild:tier`. Dots within an ID remain part of that name. Bare faction
references show the faction name; use `:standing` for a number and `:tier` for a reputation tier.
`faction:<id>:name` and `item:<id>:name` are explicit display-name forms.
`character:inventory:<item>` and `character:inventory:<item>:name` are equivalent item-name
references. They read the held display name, falling back to the declared item name
when unheld. A divisible item has one held tally; a non-divisible item reads its front group.
The item definition's
`name-agreement` and `uncountable` settings still control item grammar. After a character ID,
`inventory` is reserved for this namespace rather than a character property. The bare
`character:inventory` namespace has no printable value. `item:<id>` and `item:<id>:name` always
read the declared name and remain read-only.
For these terms, see the [glossary](glossary.md).

Any character id can replace `player`.

`item:<id>:<property>` reads the current value of a declared custom item property. You can
change this world-level value without holding the item.
Engine item settings keep their existing meanings and are not custom properties.

| Text manipulator    | Effect                                                                                       |
| ------------------- | -------------------------------------------------------------------------------------------- |
| `#possessive`       | Grammatically correct English possessive (Chicago style): `Mara's`, `Burns's`, `the guards'` |
| `#capitalize`       | First letter upper case                                                                      |
| `#upper` / `#lower` | Case                                                                                         |
| `#a`                | Prefix with `a`/`an`; use `some` for plural or uncountable names                               |
| `#the`              | Prefix with `the`                                                                            |
| `#this` / `#that`   | Prefix with `this`/`that`, or `these`/`those` for plural agreement                               |
| `#bold` / `#italic` | Apply bold or italic formatting to the value                                                  |

**Numeric modifiers.** Apply `#round`, `#round-up` or `#round-down` to an exact
numeric expression. Each returns a whole-number-valued **number**, so the result remains usable
in arithmetic, comparisons, conditions, assignments and substitutions:

```tale
~ var:loss = (player:hp * 0.1)#round-up
@requires ((var:loss)#round-down) >= 1
{(var:loss)#round#one-many("point", "points")}
```

`#round` chooses the nearest integer, with midpoint ties away from zero (`2.5` becomes `3`,
`-2.5` becomes `-3`). `#round-up` is the mathematical ceiling (`-0.1` becomes `0`), and
`#round-down` is the mathematical floor (`-0.1` becomes `-1`). They use the exact value, not its
displayed decimal, have no int32 result limit, and chain from left to right. Parenthesize a
compound expression before applying a modifier. These operations only return a value: displaying
or evaluating one does not change the source variable; an explicit assignment stores the result.

`#bold` and `#italic` produce formatted text without changing its characters. They may follow
text manipulators, and may be chained with each other; text manipulators cannot follow them. Use
`#upper#bold`, not `#bold#upper`.

Prose formatting is syntax sugar for the same style model: `**{player:first-name}**` and
`{player:first-name#bold}` compile to the same styled substitution. Italic delimiters similarly
correspond to `#italic`. This does not turn a default into an alias: a textless choice still has no
authored label, and its **Continue** label is chosen by the player.

**Pronoun properties.** `{player:pronoun}` is shorthand for `{player:pronoun:subject}`.
Choose a stored form with property access, then chain text manipulators after the value:

| Write                                         | `she`     | `they`       |
| --------------------------------------------- | --------- | ------------ |
| `{player:pronoun}`                            | she       | they         |
| `{player:pronoun:subject}`                    | she       | they         |
| `{player:pronoun:object}`                     | her       | them         |
| `{player:pronoun:possessive-pronoun:determiner}`                 | her       | their        |
| `{player:pronoun:possessive-pronoun:independent}`  | hers      | theirs       |
| `{player:pronoun:reflexive}`                  | herself   | themselves   |
| `{player:pronoun:reflexive#capitalize}`       | Herself   | Themselves   |

The determiner goes before a noun (`her book`); the independent possessive stands
alone (`hers`). Custom sets use their declared `possessive-pronoun` values.
These are ordinary text expressions, usable in comparisons and text assignments:

```tale
{if player:pronoun:object == "her"}She recognizes the voice.{/if}
~ var:remembered-word = (player:pronoun:possessive-pronoun:independent)
```

`#possessive` is a text transformation, not a way to select stored pronoun data.

**Singular and plural wording.** Supply two wordings with
`#one-many("singular", "plural")`:

```tale
{player:pronoun#capitalize} {player:pronoun#one-many("has", "have")} to admit it.
{guide:pronoun#one-many("was", "were")#capitalize} it worth the journey?
```

On a number-valued expression, the first string is selected when the reader-displayed
value is exactly `1`; every other displayed value selects the second. Display rounding
does not change exact state or exact comparisons. For example, a value of `0.995`
displays as `1` and selects the first string even though it is not exactly equal to `1`,
while `1 / 3` displays as `0.33` and selects the second. This works with inventory
counts, stats, number variables and arithmetic:

```tale
{player:inventory:arrow:count} {player:inventory:arrow:count#one-many("arrow remains", "arrows remain")}.
{var:coins - 1#one-many("coin remains", "coins remain")}.
```

On a pronoun reference, selection reads
the character's effective pronouns at render time, including the player's
character-creation choice. Built-in `she`, `he` and `it` select the first string;
`they` selects the second, including singular they. Custom sets use their required
`agreement` setting. On an item-name reference, selection uses its
`name-agreement`, not inventory quantity.

The selector outputs only the chosen text, not the input value. Both strings are
required (empty strings are allowed); authors control the wording, including
nonstandard grammar. Other text manipulators can follow it, as with `#capitalize`.
Inside these quoted arguments, `\"` means a quote and `\\` means a backslash.
Other backslash escapes are errors. Commas, apostrophes, braces and `#` inside a quoted string are text.

In VS Code, hover a selector to see which wording its default value or agreement chooses:

![A hover on #one-many("has", "have") showing the input "she", the selected result "has" and a description of the agreement selector](../images/vscode-hover-substitution.png)

The selector accepts **number-valued expressions, pronoun references and
item-name references**. Number expressions choose the first string when the displayed value is `1`;
pronouns use effective agreement and item names use their declared
`name-agreement`. Character names, text variables and other non-number values
are unsupported. Unsupported targets, missing arguments and extra arguments
produce TW2006; an unclosed quote can leave the substitution unclosed (TW1004).
This adds no general multi-argument manipulator support or grammar inference.

### Divisible items

Items marked `divisible: true` retain fractional inventory quantities.
This is independent of `uncountable` and name agreement. Items default to indivisible,
including shorthand declarations.

```yaml
items:
  credits: {name: credits, divisible: true}
  rope: rope
characters:
  player:
    first-name: Mara
    inventory: {credits: 100, rope: 2}
```

```tale
~ take player credits 99 * (1 - 0.1)
```

The player has exactly `10.9` credits left. Starting quantities and `give`/`take`
amounts for ordinary items round to the nearest whole number, halves away from zero,
before inventory rules apply. Omitted quantities are one; nonpositive changes have no
effect, and taking more than is held removes only what is held. A positive fractional
holding applies its modifiers once.

### Item-name grammar

Declare the displayed name's grammar, not how many inventory units exist.
Items default to `name-agreement: singular` and `uncountable: false`; shorthand
such as `sword: sword` keeps those defaults.

```yaml
items:
  sword: sword
  amulet: {name: amulet}
  pants: {name: pants, name-agreement: plural}
  handcuffs: {name: handcuffs, name-agreement: plural}
  armor: {name: armor, uncountable: true}
  boots: {name: pair of boots}
```

| Name | `#a` | `#the` | `#this` | `#that` | `#one-many("is", "are")` |
|---|---|---|---|---|---|
| sword | a sword | the sword | this sword | that sword | is |
| amulet | an amulet | the amulet | this amulet | that amulet | is |
| pants | some pants | the pants | these pants | those pants | are |
| handcuffs | some handcuffs | the handcuffs | these handcuffs | those handcuffs | are |
| armor | some armor | the armor | this armor | that armor | is |
| pair of boots | a pair of boots | the pair of boots | this pair of boots | that pair of boots | is |

```tale
{item:pants#that#capitalize} {item:pants#one-many("looks", "look")} expensive.
```

This renders "Those pants look expensive." `#one-many` outputs only the chosen
string, singular first. `uncountable` changes `#a` to `some`, not agreement:
armor still takes "this" and "is". `#possessive` also respects name agreement:
`handcuffs'` and `armor's`.

The original item reference retains its grammar throughout a manipulator chain:
`{item:pants#upper#one-many("is", "are")}` still gives "are". Inventory quantity
does not matter to an item-name reference: one unit of pants remains plural;
five swords do not change the singular displayed name. Use an inventory count
reference when wording should depend on quantity. Assigning `~ var:word = item:pants`
stores an item reference. Item variables and held item references use the item's
grammar just like `{item:pants}`: `{var:word#that}` gives "those pants", and
`{var:word#one-many("is", "are")}` gives "are". Text variables use text rules.

Choose helpers explicitly. They do not infer context, inflect nouns, count items,
or add pair/suit/unit wording. Author exceptional phrasing directly; `#a` retains
the existing a/an rules, not a pronunciation dictionary. These helpers take no
arguments; only `#one-many` accepts its exact two quoted strings.

### Remember an item

Assign an item to a variable, then use that variable in another scene:

```tale
=== crafting
~ var:first = item:iron-ore
~ var:second = item:charcoal
-> forge

=== forge
{if player has var:first and player has var:second}
* [Combine {var:first} and {var:second}] { take player var:first; take player var:second; give player steel } -> smithy
{/if}
{if var:first == iron-ore}
The ore glows.
{/if}
```

A variable first assigned `item:<id>` holds that item, not its name
text. Copy it with `~ var:remembered = var:first`. `{var:first}` displays its
name; `player:inventory:var:first:count` reads the held quantity. `give` and
`take` accept it wherever an item ID normally goes. Compare it with a bare item
ID on the right of `==` or `!=`, including `true` and `false`. If an ID conflicts
with expression syntax, use `item:<id>` instead, for example
`var:first == item:skill-check`. Quoted names do not compare item identities.
`var:first:<key>` reads or changes a declared item property. That key must have
the same scalar type on every item that declares it:

```tale
~ var:target = item:mainframe
~ var:target:unlocked = true
```

A plain item reference changes the definition, without adding the item to an
inventory. Its `name` is read-only, so assigning it has no effect.

An item variable can also hold a specific group of held copies: inside an inventory loop,
`~ var:chosen = gear` stores the group from the current pass. `has`, `take`, counts
and property reads and changes then target only that group, even when it is no longer at
the front. The reference follows its stored property values, not a copy ID:
if no group with those values remains, it holds nothing. When a story update
adds properties, a saved reference still matches its captured values; if more
than one group matches, it targets the first. A reference captured before an
item had any properties therefore targets its first held group.

Changing a non-divisible group changes one copy and moves its resulting group
to the front. The variable still refers to the original values: if its last
matching copy changed, it holds nothing. A divisible group instead changes the
entire held tally. Held `name` can be assigned text with `=` only.

An unset variable, an item removed from the story, or a missing group holds
nothing: its name is empty, `has` is false, its count is zero, and `give` or
`take` does nothing. Property reads return zero, false or empty text for nothing
or an item without that property. A plain item reference still names its item
when none is held; giving through a valid group reference grants the item's
declared values, not the group's changed values.
Changes through a variable holding nothing or an item without the property do nothing.

Initialize an item variable before the first scene:

```yaml
vars:
  chosen: item:iron-ore
  literal: "item:iron-ore"
```

The item must be declared under `items`. The unquoted reference initializes an
item variable; the quoted value is ordinary text. Item variables support `=`
only, not arithmetic or numeric assignment. Their manifest initializer or first
assignment determines their type. For a text copy instead, write `~ var:word = item:pants:name`.
Saves preserve item variables.

### Custom item properties

Custom properties are flat scalar values declared directly on an item:

```yaml
items:
  rope:
    name: coil of rope
    weight: 2
    material: hemp
    magical: false
```

Read them in any expression context that accepts their type: `{item:rope:weight}` is numeric,
`{item:rope:material}` is text, and `{item:rope:magical}` is boolean. Use them in arithmetic and
conditions as appropriate. Engine keys such as `name`, `name-agreement`, `uncountable`, `divisible`, `stowable`, and
`modifiers` retain their engine behavior and cannot be read as custom properties.

Change a definition's declared custom properties even when nobody holds the item:

```tale
~ item:rope:weight += 1
~ item:rope:magical = true
~ item:rope:material = "silk"
```

Numbers support `=`, `+=` and `-=`; text and booleans support `=` only. Existing held copies
keep their own values. Copies given later use the current definition values. Unheld inventory
property reads and item-variable references to a plain item also use the current definition.
Item names and engine keys remain read-only.

### Changing a held item property

You can read or change a declared custom property on a held item, or change its display
name:

```tale
=== blacksmith
* [Pay to sharpen your sword] { take player gold 5; player:inventory:sword:sharpness += 2 } -> forge

=== ambush
~ player:inventory:sword:durability -= 10
{if player:inventory:sword:durability < 20}
Your blade is chipped.
{/if}
```

For a non-divisible item, changing a number with `=`, `+=` or `-=` affects one copy from the front
group. That copy's resulting group moves to the front, so the next change affects it again and the
next `take` removes it. For a divisible item, the change applies to its entire held tally without
splitting it. Boolean and text properties accept `=` only. The held `name` is a text property with
the same rules:

```tale
// On a non-divisible item, this renames only the front copy.
~ player:inventory:bottle:name = "glass bottle (75% full)"
{player:inventory:bottle} / {player:inventory:bottle:name}
```

Changing a non-divisible item's name splits one copy from the front group and moves it to the front,
just like another held-property change. A divisible item's name changes on its single tally.
Initially, a held tally uses the item's current definition properties and name. Further `give`
commands add to a divisible tally without replacing its properties or name; non-divisible copies
join a group only when both its name and custom properties match. Reading uses the held value (or
the front group's value for a non-divisible item). When unheld, custom-property reads use the
current definition value, name reads use the declared name, and a change is a no-op.
`item:<id>:name` stays read-only and always reads the declaration.

`:count` still means inventory quantity. The character sheet shows each distinct non-divisible held group
on its own line, using the group's display name and adding a quantity for counts other than one.
Divisible items remain one line per item, using the tally's held name and fractional quantity.
Other custom property keys must be declared on the item. Unknown keys report TW2001.
Incompatible value types and `+=`/`-=` on text names report TW2003.

### Images

```tale
You unfold {image("maps/old_map-v2", "An old map of the northern coast.")}.

> guide: Look at {image("symbols/crown", "The king's crest")}.
* [Take {image("items/coin", "A silver coin")}] -> END
```

Both arguments are double-quoted strings, separated by a comma. The path is required,
relative to the story's `images/` folder, with an optional extension. It is a file path, not a
story identifier, so quote it even when it contains no spaces. The path stays a literal string:
braces in it are filename characters, not substitutions. Alt text is optional:
`{image("maps/old_map-v2")}`. For an image that adds no information, append
`#decorative` to hide it from assistive technology:
`{image("ornament.png")#decorative}`. Do not combine `#decorative` with descriptive
alt text; TW2015 rejects that contradiction. Missing alt on an ordinary image still
warns and uses the filename fallback. TW2016 rejects a choice label that contains only
decorative images, because it has no accessible name. Any label text, substitution or
descriptive image is trusted to name the choice.

Inside either argument, `\"` means a quote and `\\` means a backslash. Any other backslash escape
in the path is an error. Alt text follows the reader-text escape rule: a backslash before any ASCII
punctuation or symbol quotes that character, while a backslash before a letter, digit, whitespace
or non-ASCII character stays visible. Apostrophes, commas, parentheses and brackets are literal
within the quotes. Whitespace is allowed around `image`, parentheses and arguments.

Alt text uses the same template language as prose, rendered with the state where the image appears:

```tale
{image("portrait", "{guide:first-name} at the gate")}
```

That shows the guide's first name. Alt text always uses the reader-text grammar, so `{if}`,
substitutions and formatting work even when no substitution is present. Backticks are ordinary
text. The rendered alt is plain text, since an image description cannot keep bold or italic. For
example, `"**The guide**"` reads `The guide`. Use `\"` for a quote and the reader-text escapes for
literal punctuation. Unknown letter escapes remain literal instead of producing TW1014.
There is no nested `{image(...)}`. Describe the picture in words. A reference the story does not
know, such as an unknown character, is an error at that reference.

The parser preserves a literal alt after escape decoding, including empty or whitespace-only alt text.

Images work wherever narrative templates work: prose, dialogue, choice labels, formatting and
conditions. There is no image-specific surface allowlist or author image-size limit. Plain-string
fields such as scene titles do not gain template support. To show the syntax literally in prose,
escape its outer braces: `\{image("camp")\}`. Backticks do not escape a template.
The character reference `{image:name}` still means the `name` property of the character `image`.

Compilation, `talewright validate` and editor analysis check path safety, supported formats,
file existence, ambiguous extensions and missing alt through the shared resolver's
[TW2010–TW2014 diagnostics](diagnostics.md#tw2xxx-names-and-types). TW2015 rejects
decorative images with descriptive alt text, and TW2016 checks choice labels for an
accessible name.
The editor suggests paths from `images/` in the first quoted argument and refreshes
suggestions and diagnostics when files change. Lookup reads paths, not image bytes.
Omitted, empty or whitespace-only alt warns and uses sentence-case filename fallback.
That fallback is decided from the alt the author wrote, not from text a template later renders
as blank. Explicit literal alt is preserved after escape decoding. Extensionless paths select
`.png`, `.jpg`, `.jpeg`, `.webp` in that order, warning if more than one matches.
Compiled media stores the selected path including `images/`. A literal alt is stored as text.
Alt that contains a substitution or other template is stored as that template and rendered where
the image appears. The filename fallback is stored as text.
The native desktop folder player and native folder Author Debugger display these images,
as do the built-in samples in the desktop and web players. Images load only when their
mounted occurrence approaches the viewport. They fit the available width, retain their
aspect ratio, and use the rendered alt text unless marked decorative. Decorative images
stay visible, including the visible loading-failure message, but are hidden from assistive
technology. Dialogue, choices, chosen-choice history, styles and conditionals use the same renderer.

Folder images are **live files**, not a byte snapshot. Within an accepted story generation,
occurrences of the same resolved filename share a read and Blob URL while any loaded holder
remains. Alt text and style stay independent. After the last holder releases it, a later
occurrence reads again and can see edits or fail after deletion. This avoids duplicate copies,
but does not bound retention of many distinct images; no persistent cache or eviction is added. The
debugger refreshes image occurrences on accepted source/image changes; rejected source
keeps the last accepted story and images. Unavailable or undecodable images show their
effective alt and a visible, accessible failure. There is no remote fallback.

ZIP stories and browser uploads retain their compressed archive for lazy image access through
the same renderer. Untrusted archives enforce defensive expansion accounting, distinct from
folder authoring and the browser upload convenience cap. A later image failure preserves the
story and shows effective alt plus an accessible error.
Published web and desktop hosts also use the shared renderer and include declared stylesheets,
image assets and their catalogues. Web publications keep these assets as external files under the
story directory, resolved relative to the application's base path, including deployment in a
subfolder.
Serve a published web game through a web server rather than opening its HTML as a local file.
Desktop publications use the adjacent story folder. Keep the complete published output together.
See [sharing and artwork guidance](../guide/sharing-your-story.md#artwork-and-hosting-size) for
hosting-size warnings and platform verification limits.

The Markdown `![alt](path)` form is not supported and reports TW1015.

## 4. Expressions

```
or / and / not            boolean logic
== != < <= > >=           comparison
+ - * /                   exact arithmetic
player has rope           inventory check (any character id)
player has rope 2         at least 2 ropes (or use a numeric expression)
player:inventory:rope:count
                          quantity of rope held by a character; 0 if not held
player:inventory:sword:sharpness
                          front held copy's property, or the current definition value if not held
player visited temple.hall
                          whether the player has entered the scene
player first-visit temple.hall
                          whether this is the player's first visit (temple.hall:player:visits == 1)
temple.hall:player:visits  number of times the player has entered the scene
scene:player:visits       number of times the player has entered the expression's owning scene
true false 12 "text"      literals
hostile … allied          reputation tier names (compare with faction:<id>:tier)
@CanPickLock              named predicate registered from C# (see C# extensions)
```

Types are checked at compile time (number, bool, text, tier).
Use decimal literals such as `.25` and `0.25`; numeric variables may use decimal
initial values, including exponent notation such as `1e2` with exponents from
`-1000` through `1000`, and remain exact through arithmetic and comparisons. For
example:

```yaml
game:
  talemark: 2
vars:
  amount: 0.25
```

```tale
{if var:amount == 1 / 4}The values are equal.{/if}
```

See the [language-version guide](../guide/language-versions.md) for help updating a Talemark 1 story.
Only player visits are tracked. Scene visit counts are numeric, including for hubs; `scene` refers
to the scene that owns the expression, even when that expression is evaluated in a hub offer.
`<scene-id>:player:visits` refers to a named scene. Manifest triggers and character-sheet rules have
no containing scene, so `scene:player:visits` continues to read the player's current scene there.
Inventory counts are numeric, read-only references for any declared character and item. An item
not held has a count of `0`; use `give` or `take` effects to change inventory.
`player has rope` checks for any positive quantity. `player has rope 2` checks for at least 2;
the amount can be an expression such as `var:price / 2`. A supplied zero checks whether the
count is at least zero, not whether anything is held. Divisible items and amounts
are compared exactly, without rounding. Item variables can be used in place of the item ID.
Choice history is replay input, not directly queryable in Talemark. There is no general choice or
event-history query syntax; use flags or variables to track other authored history.
Use parentheses to group expressions, for example `(true)`.
Put spaces around subtraction: `player:hp - 3` subtracts three, whereas
`player:hp-3` refers to a stat named `hp-3`. Hyphens and dots are allowed inside identifiers.
See the [operator registry](talemark-operators.md#names-and-values) for exact naming rules.

## 5. Effects

### Text variables

Declare text with a quoted initial value under `vars` in `story.talewright.yaml`:

```yaml
vars:
  weather: "sunny"
  remembered-weather: ""
  numeric-label: "12"
```

Use the same variable references in Talemark:

```text
~ var:remembered-weather = var:weather
~ var:weather = "stormy"
The weather is {var:weather}.
{if var:weather == "stormy"}Find shelter.{/if}
{if var:weather != var:remembered-weather}It has changed.{/if}
```

A variable's initial value fixes its type. Text assignment copies the value at that
moment, not a live link to the source variable. Empty text and non-ASCII text are
preserved. Quoted numbers such as `"12"` are text, not numbers.
Text supports `=` and case-sensitive `==` / `!=`, not arithmetic, `+=`, `-=`,
ordered comparisons, concatenation, or automatic conversion to/from numbers.
### Declaring variables in Talemark

An assignment can introduce a variable without a manifest declaration:

```text
~ var:weather = "stormy"
~ var:remembered-weather = var:weather
```

Declarations are discovered across the whole story before play, so references in
earlier scenes or other files work. Implicit text starts as `""`; implicit numbers
start at zero. Discovery does not execute the assignment: an unvisited scene cannot
change the weather. Assignments only copy values when their effects execute.

Manifest declarations establish types first. Otherwise, the first assignment
establishes the type: `.tale` files are inspected in ordinal path order, effects in
source order (left to right within a list), then trigger effects in manifest order.
That order does not depend on filesystem enumeration or the reader's choices.
Later incompatible assignments are errors, not type changes.

Types can flow through forward references and assignment chains. Arithmetic and
compound assignments require numbers. When a chain has no resolvable type (for
example, two variables only assigned from each other), the compiler reports
TW2007: add an explicit manifest initial value to establish the type.

Talemark expression strings decode `\"` and `\\` exactly once:

```tale
~ var:nickname = "Joel \"big buck\" Bennet"
~ var:path = "C:\\stories"
~ var:label = "M16 ({var:bullets} {var:bullets#one-many("bullet", "bullets")})"
~ player:inventory:m16:name = "M16 ({var:bullets} {var:bullets#one-many("bullet", "bullets")})"
{if var:label == "M16 ({var:bullets} {var:bullets#one-many("bullet", "bullets")})"}Loaded.{/if}
```

The first two values contain ordinary quotes and a single backslash. In the interpolated examples,
the substitutions are evaluated when the expression is evaluated; `#one-many` chooses its first
argument only for the value 1. Use `\{` and `\}` for literal braces inside an expression
string or `#one-many` argument. A quoted string with no substitutions remains a
literal `Text` value. These interpolations produce plain text: `#bold`, `#italic` and
`{image(...)}` are compile errors inside them. Other escapes such as `\n` are errors; this does not
change YAML quoting or ordinary dialogue. Image paths do not interpolate. See the
[operator registry](talemark-operators.md#reader-text-quotes-and-escapes) and runnable
[TextVariables example](../../examples/TextVariables).

`#one-many` arguments can also contain plain-text substitutions:
`{var:count#one-many("{item:stone#lower}", "{item:stone#lower}s")}`.

#### Fragments in expression strings

An expression string or `#one-many` argument can insert a fragment with `{fragment id}`:

```tale
~ var:label = "Pack: {fragment shared.supplies}"
{var:count#one-many("{fragment shared.one}", "{fragment shared.many}")}

=== shared.supplies
@fragment
{var:count} {var:count#one-many("ration", "rations")}
```

The fragment's substitutions stay live: they are evaluated with the current state each time the
expression is evaluated, exactly as if they were written in the string. In these slots the fragment
must be empty or a single paragraph on one line containing only text, substitutions and nested
fragment uses. Formatting, images, speech, `{if}` conditions, line breaks and multiple paragraphs are
TW1020 errors at the use; the same fragment can still contain them when used in prose. The body keeps
its normal reader-text escapes, so `\{` in the fragment is a literal brace. An escaped `\{fragment id}`
in the string stays literal text. `scene:` in the body names the scene that contains the string, and
nesting, cycles and the unused warning work as for prose uses.

Separate effects with `;` on a `~` line or inside a choice/outcome's `{ }`.
Triggers and leveling settle after the whole batch, before the next line. For example,
if a character holds 10 credits, `~ take player credits 10; give player credits 7`
never exposes the temporary zero count to triggers.
Writing those effects on two `~` lines creates two batches instead.

```
player:hp -= 3            stat arithmetic (= += -=), clamped to min/max
faction:explorers-guild:standing += 5
var:torches-lit = 2
set flag:door-open        / clear flag:door-open
give player relic         / give player torch 2
take player rope
```

## 6. Skill checks

`skill-check [actor] stat [dc number-expression][, hidden]` is an expression:

- Without `dc`, it returns the ruleset's numeric total (the roll plus modifiers, or the ruleset's
  no-dice result).
- With `dc`, it returns the ruleset's boolean success result; custom rulesets need not use a simple
  `total >= dc` comparison.
- The actor is optional and defaults to `player`. The stat must be declared in the ruleset.
- `, hidden` suppresses the check note, not the check event or its result. Checks are visible by default.

Use the expression in `{if}` conditions, choice `(requires ...)`, scene `@requires`, and numeric
effect assignments. It is also allowed in trigger `do` effects, but not in trigger `when` conditions:

```tale
=== morgue
@requires skill-check perception dc 12, hidden

{if skill-check perception dc 5, hidden}
The wound is clear. {if skill-check perception dc 10}It was made by a serrated blade.{/if}
{/if}

~ var:roll = skill-check perception, hidden
{if var:roll >= 10}You notice something.{/if}
{if var:roll >= 15}You identify it.{/if}

* [Try the shortcut] (requires skill-check guide athletics dc 12, hidden) -> upper-room

::: skill-check perception dc 12
success: -> temple.upper
failure: -> temple.hall
:::
```

The numeric form stores one result for later comparisons; it does not reroll for each threshold.
Separate authored `skill-check` expressions have separate identities, including nested checks of the
same stat. `and`, `or`, and `not` compose normally; boolean operators short-circuit from left to right,
so a check on an unevaluated side does not run. Each expression check resolves at most once per scene
visit, including repeated rendering or evaluation; returning to the scene creates a new visit and a new
result. `::: skill-check ...` blocks and choice checks with `success:` / `failure:` outcomes remain
available for explicit branches. Each outcome's effects run as one batch; a divert leaves immediately.

During play, the check note appears when the result is resolved unless the check is hidden. Scene and
map previews do not execute checks; they mark check-dependent content as depending on the named skill.
Debugger traces and previews do not add events.

Rolls use the keyed deterministic identity from [#268](https://github.com/squid-farm/talewright/issues/268):
scene, actor, stat and source occurrence, plus the scene visit. Prose, source locations, difficulty,
outcomes and checks for other stats do not shift the roll. History, Back/Forward and save/load replay
recompute the same keyed roll and verify the same events. Saved `SkillCheckResolved` events are replay
evidence, not an outcome cache; this feature adds no separately stored result or save-format change.

Both built-in rulesets (`none` and `rpg`) resolve standard checks as `d20 + modifier` against the DC:

- A stat with `category: attribute` adds `floor((score - 10) / 2)`.
- Other stats add their value and, when defined, their governing attribute's modifier.
- With `randomness: off`, the ruleset supplies the deterministic no-dice result.

A C# ruleset can define its own check rule; a ruleset without one rejects `skill-check` (TW3005).

## 7. Diagnostics

Every compiler message has a stable code (`TW1xxx` syntax, `TW2xxx` names and types, `TW3xxx` story
structure, `TW4xxx` story.talewright.yaml) and a `file:line:column` location. See [error codes](diagnostics.md)
for what each one means and how to fix it.
