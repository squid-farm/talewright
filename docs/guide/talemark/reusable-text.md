# Reusable text

Use a **fragment** for reusable, read-only text. Use a **partial** when the shared passage also needs
to apply effects. Both are declared with an ID and inserted where their text belongs.

## Complete example

`story.talewright.yaml`:

```yaml
game:
  id: toll-road
  title: The Toll Road
  start: gate
  talemark: 2
characters:
  player: { first-name: Ada }
vars:
  coins: 3
```

`story.tale`:

```tale
=== gate
@title Toll Gate

The keeper points to the road.
{fragment common.greeting}
{partial common.toll}
* [Continue] -> road

=== road
@title The Road

{fragment common.greeting}
The road leads north.
* [Finish] -> END

=== common.greeting
@fragment
The keeper recognizes you from the last time you passed.

=== common.toll
@partial
{if var:coins > 0}
You leave one coin at the gate.
~ var:coins -= 1
{else}
You have no coins left to pay.
{/if}
```

## Declare and insert a fragment

Put `@fragment` directly below a declaration such as `=== common.greeting`. The passage is not a
scene and cannot be entered by a divert. Insert it in reader text with `{fragment common.greeting}`.
Its paragraphs, substitutions and conditions appear as if written at the use. It can be inserted
more than once or in another file.

A fragment is read-only: it cannot contain effects, choices, diverts or skill checks. It is the
right choice for recurring descriptions, greetings or other prose that does not change story state.

## Declare and insert a partial

Use `@partial` instead when the shared passage needs effects. Insert it with
`{partial common.toll}` alone on a line in a scene. Its text, conditions and effects run at that
point in order, as if written in the scene. The example uses a partial to show the same toll
message and update the coin count together.

A partial can insert a fragment, but cannot contain choices, diverts, skill checks or another
partial. A fragment cannot insert a partial. Neither kind is a scene; fragments and partials share
the scene ID namespace, and one declaration cannot be both kinds.

Use a fragment when only the words need to be reused. Choose a partial when the words and their
state changes belong together. If the reusable passage needs choices or a divert, keep it in a
scene instead.
