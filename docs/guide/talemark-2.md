# Talemark 2

Talewright uses Talemark 2. You can omit `game.talemark` in `story.talewright.yaml` or write it
explicitly as `2`:

```yaml
game:
  talemark: 2
```

Talemark 2 lets numbers keep their fractions. For example, `1 / 4` stays `0.25` instead of becoming
`0`. Number variables and resource stats can keep fractional values too, as can items you mark
`divisible: true`.

Talemark 1 is retired. Explicit `talemark: 1` fails to compile; an unmarked older story now uses
Talemark 2 and its calculations may change. Already-published games keep their bundled player.

The [language-version guide](language-versions.md) explains how to migrate your story or reopen
older saves with a compatible v0 player.
