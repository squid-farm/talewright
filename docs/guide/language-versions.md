# Talemark language versions

Talewright uses Talemark 2. New stories can omit `game.talemark`; the default is fixed at 2.
Existing stories with `talemark: 2` need no change. `game.version` is separate and still identifies
your own story release. If you include `game.talemark`, write it as the plain integer `2`:

```yaml
game:
  id: my-story
  title: My Story
  talemark: 2
  start: beginning
```

The compiler rejects alternate spellings such as `"2"`, `2.0` and `2e0`, even if your YAML editor
normalizes them to the same number. Explicit `talemark: 1` is rejected with a retirement error.
Older unmarked stories are indistinguishable from new ones, so they now compile as Talemark 2
without a notice. Review an unmarked story written for an older player before republishing it.

## What changes in Talemark 2?

Talemark 1 uses whole numbers. Division drops the fraction toward zero, and arithmetic is limited
to the range of a 32-bit signed integer. When a result goes beyond that range, it stops at the
nearest limit. Talemark 2 keeps exact fractions instead: `1 / 4` and `.25` have the same value.
Division by zero still returns `0` without interrupting play.

In Talemark 2, number variables and resource stats can keep fractions. Items can too, if you
declare them with `divisible: true`. Other values, including attributes, skills, faction standing,
XP, levels, ordinary item counts, visits and check difficulty, stay whole. At those whole-number
boundaries, incoming fractional amounts round to the nearest whole number, with halves away from
zero. A fractional resource used in a check is rounded for that check; the stored resource doesn't
change.

Players see numbers rounded to at most two decimal places. Halves round away from zero and trailing
zeros are omitted, but the stored value stays exact. For example, `1 / 3` displays as `0.33`, and
`0.995` displays as `1`. Comparisons still use the exact values. `#one-many` uses the displayed
value, so `0.995` selects the wording for one even though it doesn't compare equal to `1`.

## Moving an existing story

An already-published game keeps its bundled player. To keep running a Talemark 1 story, use the
player it was published with or a compatible v0 player. The [v0.8 preview release](
https://github.com/squid-farm/talewright/releases/tag/v0.8.0-preview.1) includes the CLI and
standalone player templates for publishing a copy of the old story. Use the exact original player
and story revision for older saves.

1. Keep a copy of the original story and its compatible player. Export copies of your saves before
   changing anything; [backing up saves](playing-and-saving.md#backing-up-and-moving-saves) shows how.
2. Replace `talemark: 1` with `talemark: 2` or omit the setting. Review calculations and conditions
   that relied on truncating division or saturating at 32-bit limits. Use explicit numeric
   modifiers where needed: rounding toward zero is `#round-down` for nonnegative values and
   `#round-up` for negative values.
3. Check values that must stay whole, and mark an item `divisible: true` only if fractions make
   sense for it. Use `item:<id>:name` when copying an item's name into a text variable; a bare item
   reference can initialize an item variable. Escape literal braces in expression strings and
   `#one-many` arguments as `\{` and `\}`.
4. Validate and play the story on the player and publishing target you plan to use. Check choices,
   triggers, and visible text that depend on the changed behavior.

The current player only accepts format-6 Talemark 2 saves. It does not convert Talemark 1 saves or
save formats 4 and 5, even if they contain a checkpoint. Continue that playthrough with the
original player and story, or start a new one in the updated story. A failed load leaves the
original save and active game untouched. See [updating a story with existing saves](
playing-and-saving.md#updating-a-story-with-existing-saves) for the continuation rules for supported
saves.
