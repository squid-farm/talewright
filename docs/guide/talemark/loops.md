# Loops

Loops repeat story text or rules for items in a character's inventory, or for a counted number of
passes. They use block directives on their own lines.

## Complete example

`story.talewright.yaml`:

```yaml
game:
  id: packing-practice
  title: Packing Practice
  start: camp
  talemark: 2
  randomness: off
  ruleset:
    stats:
      - { id: nerve, name: Nerve, category: custom, min: 0, max: 10, default: 0 }
characters:
  player:
    first-name: Alex
    stats: { nerve: 3 }
    inventory: { rope: 1, torch: 2 }
items:
  rope: { name: coil of rope, wet: false, uses: 3 }
  torch: { name: torch, wet: true, uses: 2 }
vars:
  rounds: 2
  chosen: item:rope
```

`story.tale`:

```tale
=== camp
@title Camp

You unpack your bag.
{for gear in player:inventory}
You find {gear#a} with {gear:uses} uses.
{/for}
* [Choose something to pack] -> choose
* [Practice] -> practice

=== choose
@title Choose an item

Choose an item to pack.
{for held in player:inventory}
* [Pack {held#a}] { var:chosen = held } -> packed
{/for}
* [Back to camp] -> camp

=== packed
{var:chosen#the#capitalize} is ready with {var:chosen:uses} uses.
* [Choose again] -> choose
* [Finish] -> END

=== practice
@title Practice

{for 3}
You repeat the drill.
{/for}

{for var:rounds}
{if skill-check nerve dc 12, hidden}
You steady your hand.
{else}
You lose your grip.
{/if}
{/for}

{for round in 2}
Round {round} is complete.
{/for}
* [Return to camp] -> camp
```

## Inventory loops

`{for gear in player:inventory}` runs once for each held group. Any declared character works, for
example `{for gear in guide:inventory}`. It follows item declaration order
under `items:`, then the group's front-to-back order. A divisible item is one group and gets one
pass; an empty inventory gets none. Talewright fixes the groups when the loop starts, so inventory
changes in its body do not change the remaining passes.

The loop name refers to the current held group, and works like an item variable while the body
runs. Use `{gear}` or `{gear#a}` for its name, `{gear:uses}` to read a property, or `gear` in
conditions and effects. You can remember the group for later with `~ var:chosen = gear`; an item
variable can then refer to that particular held group outside the loop. The group belongs to the
character the loop goes through, so take from that character: inside
`{for gear in guide:inventory}`, write `~ take guide gear`.

`~ give player gear; take guide gear` gives the player one copy (or one unit of a divisible item)
and removes up to one from the guide's group. Giving uses the item's definition, not the group's
changed name or properties. If the player already holds a divisible item, its existing name and
properties stay unchanged. This does not hand over the whole group.

An inventory loop can offer one choice per held group. When it contains choices, the loop body may
contain only choices and conditions whose branches contain only choices. Put a fallback choice
outside the loop in case the inventory is empty. The selected choice can use its loop name in its
label, requirement, skill check or effects, even though the choice is made after the loop finishes.

Loops cannot be nested. A loop name is available only
in the written body, not in an inserted fragment or partial, or after `{/for}`.

## Counted loops

`{for 3}` repeats its body three times. The count can also be an expression, for example
`{for var:rounds}`. Talewright evaluates the count once when the loop starts; changing the variable
inside the body does not change the number of passes. Zero or negative counts skip the body.

Each pass runs its own checks, so a skill check inside a loop can have a different result on every
pass. A named pass such as `{for round in 3}` starts at 1 and can be used in text, conditions and
effects. The pass name is read-only and available only in the written body.

A counted loop runs at most 10,000 passes. A literal count above that limit, or a literal fraction,
is a compile error. If a computed count is a fraction, the loop skips its body and the Author
Debugger records `InvalidLoopCount`. A computed whole count above the limit runs 10,000 passes and
the debugger records `LoopPassLimit`. Counted loops cannot contain choices.
