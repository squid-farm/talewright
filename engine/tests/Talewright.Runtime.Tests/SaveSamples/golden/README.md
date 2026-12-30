# Golden saves

The quick, named and autosaves were written by the engine from the sample sources as they were checked in. The trigger checkpoint uses the test-only source overlay described below. These fixtures use replay-evidence version 4 and the keyed-roll contract. `GoldenSaveTests` loads each save against its corresponding source and checks the restored scene, cursor, state and replay evidence. Tests only read these files. They never regenerate them.

All fixtures use format 6 and Talemark 2. They replay every saved choice and compare the result
with the stored replay evidence. If an engine change alters gameplay (rule maths, trigger timing,
evaluation order, compiler binding or emitted events), these saves may stop loading. The
continuation fixture also tests resuming from the checkpoint after an incompatible update.

## What each save covers

The Lost Relic saves come from one playthrough of [`samples/LostRelic`](../../../../../samples/LostRelic) with seed `42`, randomness `checks-only`, and the default character from the `explorer` creation preset:

1. Continue, Haggle for supplies, Sign the expedition register, Continue. This is a camp hub selection; `camp.hub` is visited twice.
2. Set out for the temple, Tie off the rope and cross carefully, Make camp before the climb, Eat a ration, Share supper by the fire, Continue, Stand your ground. Courage reaches 10 and the `courage-earned` trigger fires.
3. Catch your breath, Press on at dawn, Force the door. The d20 Athletics check rolls 19 and succeeds into `temple.hall`; the Perception check there rolls 7 and fails.

| File | Written as | Covers |
| --- | --- | --- |
| `lost-relic-quick.twsave` | Replay-only Quick Save after step 2 | Character creation, hub selection, the trigger firing, visit counts |
| `lost-relic-continuation.twsave` | Quick Save after step 2 | Replay and checkpoint continuation across an incompatible update |
| `lost-relic-trigger.twtrigger` | Trigger checkpoint after step 2 | The `courage-earned` checkpoint envelope and restoration of the same playthrough |
| `lost-relic-slot.twsave` | Named save after step 3, then Back | Redo: cursor 13 of 14 choices. Going forward replays the keyed check results |
| `lost-relic-autosave.twsave` | Autosave after going forward again | The keyed Athletics and Perception check results and route |
| `csharp-story.twsave` | Save at the ending of [`examples/CSharpStory`](../../../../../examples/CSharpStory), seed `7` | Replay identity of the extensions registered in `StoryExtensions.Create()` |
| `loop-replay-v6.twsave` | Test-only story, seed `42`, saved at `done` | A market hub offer with `@hub-effect`, selecting `apple` on the later inventory-loop pass, and two counted-loop skill checks |

The checked-in Lost Relic does not mark `courage-earned` as a saving trigger. To exercise the trigger-checkpoint envelope without changing the sample story's behavior, the checkpoint test compiles a test-only source overlay that adds `save: true` to that existing trigger. It replays the quick-save choices, then pins and restores the resulting `TriggerSaveCodec` envelope. The other Lost Relic saves use the unchanged sample source.

The loop fixture's test-only story is compiled in `GoldenSaveTests`: choose the `offer` from the `camp` market hub, select the `apple` choice on its later inventory pass, and continue through the two checks in the counted loop. The test pins the save bytes and restores the fixture through both replay and checkpoint paths; no sample story or existing golden save is changed.

Each save has a fixed summary time. `GoldenSaveTests` pins the standalone save-file hashes and the
trigger save's decompressed MessagePack body hash. It does not pin the trigger envelope's compressed
bytes: zlib output can vary across machines even when the decoded body is identical. The trigger test
also checks the envelope header and trigger ID, then compares the raw decompressed body with the body
generated from the same playthrough.
The Talemark 1 retirement regenerated these playthroughs with the same seeds, choices, cursors,
character selections and summaries. The older bytes aren't accepted by the current player.

The separate [`fractional-v6.twsave`](../fractional-v6.twsave) fixture records Talemark 2 state:
one-third in a variable and divisible inventory, and 59/3 HP. `StoryHistoryTests` pins its bytes,
restores both replay and checkpoint paths, then verifies further exact arithmetic.

## Changing these files

Changing, removing or regenerating a golden save is a compatibility break. It needs:

- an explicit decision by the project lead;
- a version bump;
- migration notes for players with existing saves.

Edits to the Lost Relic or CSharpStory sources normally keep these saves loading.
The keyed-roll change is an approved compatibility break: it bumps replay evidence to version 4,
regenerates all five fixtures, and does not migrate pre-change saves.
An explicitly approved incompatible Lost Relic update requires a version bump and
a player-facing migration note; regenerate only the affected Lost Relic fixtures.
The 0.5.0 update intentionally makes 0.4.0 Lost Relic saves incompatible because
the dream now reads glyph-mark inventory counts instead of the separately stored
`marks` variable. There is no automatic migration.
The 0.6.0 update intentionally makes 0.5.0 Lost Relic saves incompatible because
the story now starts with the initially true `guide-doubtful` flag and stores the
altar's `altar-reading` check total. The four Lost Relic fixtures were regenerated
on the same route, seed and summaries. There is no automatic migration.

If a golden-save test fails after an engine change, assume the engine change is wrong. Do not update the fixture to make it pass.
