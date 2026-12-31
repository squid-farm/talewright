# Talewright.Runtime — the engine loop

Runs a compiled `StoryDefinition`. It is the only project that touches every layer: Core state, Rules
(effects, checks, triggers, storylets), Narrative (rendering) and the compiled Talemark model. Use
`StoryPlaythrough` to own player navigation in a host-independent way. It wraps `StoryHistory`, which
automatically accepts bare diverts, retains every reached passage and exposes replay and saves.

```csharp
var playthrough = new StoryPlaythrough(story, seed: 1234);
playthrough.Transitioned += transition =>
    Console.WriteLine($"{transition.Type} at revision {transition.Revision}");
playthrough.Start();
var presented = 0;
while (true)
{
    foreach (var passage in playthrough.Transcript.Skip(presented))
        Console.WriteLine(passage.Frame.Document.ToPlainText());
    presented = playthrough.Transcript.Count;
    if (playthrough.AutomaticContinuationError is { } error)
        throw new InvalidOperationException(error);
    if (playthrough.Current.IsEnded) break;
    foreach (var entry in playthrough.Current.Menu)
        Console.WriteLine($"{entry.Number}. {entry.Text}{(entry.IsAvailable ? "" : " (unavailable)")}");
    if (playthrough.Current.Choices.Count == 0) break;
    playthrough.Choose(playthrough.Current.Choices[0].Key);
}
```

`Start` is explicit so a host can wait for a resume/new-game decision before signaling startup. A
successful start, choice, back, forward, restart, history replacement or load increments the playthrough's
local `Revision` and raises `Transitioned` once; rejected operations raise no notification. The event
contains only the transition type and revision, not a copied frame or state snapshot. Read the current
`StoryFrame`, `IGameStateView`, transcript and cursor from the playthrough when notified.

Pass an `ISaveStore` to share save orchestration as well as navigation:

```csharp
var store = new FileSaveStore("./saves");
await using var playthrough = new StoryPlaythrough(story, seed: 1234, saveStore: store);
playthrough.Transitioned += transition =>
    Console.WriteLine($"{transition.Type} at revision {transition.Revision}");
playthrough.Start();
playthrough.Choose(playthrough.Current.Choices[0].Key);
await playthrough.SaveAsync("Checkpoint");
playthrough.Choose(playthrough.Current.Choices[0].Key);
await playthrough.LoadAsync("Checkpoint");
```

`Start()` begins a new game and queues its initial autosave and trigger checkpoint when applicable;
`Start(history)` adopts a host-validated resume without writing a new autosave. Later choices and
restarts queue autosaves and trigger checkpoints in order. `SaveAsync`, `QuickSaveAsync` and `LoadAsync`
coordinate named and reserved-slot persistence; a load restores a candidate before replacing active
history and emits one `Load` transition only after that replacement succeeds. Failed operations throw
and are also exposed through save-state properties and `SaveStateChanged`; automatic-write failures
remain available for retry. `CheckAutosaveForResumeAsync` reads and validates a candidate without
deciding whether to resume it. Dispose the playthrough with `await using` so pending writes become stale
and cannot publish state afterward.

The host still chooses and registers the `ISaveStore`, decides whether to resume a checked autosave,
and owns prompts, save-list presentation, import/export file pickers, dialogs, focus and scrolling.
Runtime owns save/load execution, checkpoint replacement validation, autosave recovery preservation,
trigger-save and autosave ordering, pending/error state and teardown. The API has no Blazor, DOM or
JavaScript dependency.

`Menu` contains every shown entry in display order; `Choices` contains only entries that can be selected now.
An active frame may have no available choices. `StoryHistory` is the lower-level history primitive, while
`StorySession` and `IStorySession` expose individual transitions for replay and author tooling, including
synthetic Continue choices.

## Files

| File | Contents |
|---|---|
| `IStorySession.cs` | `Start()`, `Choose(key)`, `Current`, `State` (`IGameStateView`), `Events`, `Seed`, `Story`. |
| `StorySession.cs` | The loop: entering scenes, building choices, resolving choices. The class doc comment is the spec. |
| `SceneExecutor.cs` | Source-order step execution, branch decisions, effect batches, checks and inline notes; reached choices become candidates for the shared availability path. |
| `StoryFrame.cs` | `StoryFrame(Scene, Title, Document, Choices, IsEnded)`; `ContinuesPrevious` tells a presentation layer to join this passage to the previous one, and `ClearsPrevious` marks a new screen. `Choices` contains available choices, while `Menu` preserves the full numbered menu, including shown-but-unavailable entries. |
| `EventNarrator.cs` | Events → `RenderedNote`s ("Gained: rope", "Hit Points −3 (7)", "Athletics check: 10 +2 = 12 vs DC 12 — success", "Explorers' Guild −20 (now Unfriendly)", "Level 2!"). Other characters' changes are prefixed with their name. |

## The loop, briefly

Full description in [architecture §5](../../../docs/developer/architecture.md#5-the-engine-loop-in-detail).

- **Enter scene:** `SceneEntered` → settle visit-trigger consequences → execute ordered steps. Render prose at
  its line; decide each block condition once; apply each effect batch, settle triggers/leveling and insert notes
  there. Checks resolve at their line. A reached divert stops execution with Continue (or a final END frame).
  Otherwise combine collected choices with eligible hub storylets. Both sources use the same
  choice-candidate availability and view builder. The hub limit caps generated choices, while the
  combined menu sorts written and generated choices together by priority.
- **Choose:** `ChoiceMade` → choice effect batch → optional check/outcome batch → explicit target.
  `AfterBatch` settles triggers and leveling after each complete batch. `BeforeTransition` clears the old
  continuation and entry boundary. Choice consequences appear at the top of the next frame.

## Choice keys

| Key | Meaning |
|---|---|
| `c0`, `c1`, … | explicit `*` choices, by position in the scene |
| `storylet:<scene-id>` | a hub storylet |
| `continue` (`StorySession.ContinueKey`) | the synthetic Continue after an entry check or before a divert |

Keys distinguish choices in the live session. Explicit `cN` keys are position-derived and may change
when choices are inserted or reordered. Saves use separate gameplay-outcome identities and replay
evidence; the UI keys alone are not the cross-revision save/replay contract.

## Headless author scene playtesting

`AuthorSession` is the headless API behind the Author Debugger. It is for authoring tools only and
never writes player saves. Start directly at a scene without playing the scenes before it:

```csharp
var author = AuthorSession.Create(story, new SceneId("finale"), new AuthorSetup
{
    Flags = new Dictionary<FlagId, bool> { [new("has-key")] = true },
    Stats = [new AuthorStatValue(EntityId.Player, new StatId("str"), 16)],
}, seed: 42, character: selection); // null for a fixed-protagonist story
StoryFrame frame = author.Current;
author.Choose(frame.Choices[0].Key);
```

Setup accepts only declared flags, integer variables, character base stats,
absolute inventory quantities (zero removes the item), and faction standings.
Unknown IDs, duplicate character/stat or character/item pairs and negative item
quantities throw before entry. Stats use existing domain clamping: `Setup`
retains requested values; `Checkpoint.State` exposes actual values before entry.
Selection and setup collections are copied. State/event views are stable
read-only snapshots; mutable `GameState` is not exposed.

A fresh jump initializes the world and validated character, applies setup
**before trigger priming**, then enters the target once through the normal
engine loop. Setup does not fabricate prior choices, visits, trigger firings or
dice. Target entry effects, checks, triggers and leveling run normally.
`IsSynthetic` is always true: reaching a scene this way is not proof of normal
reachability. Visit/fired-trigger history and dice position cannot be edited.

`JumpFresh(target, setup, seed, character)` replaces the run only after a separate
candidate succeeds. It discards progress and does not implicitly inherit the
old setup, character or seed; omitted seed follows normal story/random defaults.
Creation stories must supply a valid character again. `Choose` likewise rebuilds
a candidate and commits it only on success, preserving the active frame, state,
events and checkpoint if a predicate, check or trigger cascade throws.

`Checkpoint` captures the latest scene's boundary **before** its visit event,
entry effects, triggers and entry check. It exposes pre-entry state, events,
seed, recorded roll count and pending transition notes. `checkpoint.Reenter()` returns
an independent candidate at the displayed scene, including its normal entry.
The checkpoint retains a private replay recipe, not just an event snapshot:
re-executing the prefix reconstructs trigger-edge memory and pending actions.
Prior choice/check effects are replayed before target entry; entry effects and
entry-check dice are not applied twice. A transition ending without another
scene entry has no checkpoint.

Replay requires the same unchanged compiled story and deterministic, side-effect-free
extensions, just like ordinary choice replay. Session isolation cannot undo
external effects performed by custom C# delegates. Rebuilding costs time
proportional to the selected path; there is no command-count limit.
Player-save compatibility is never bypassed. Portable author recipes are described below.

### Portable author scenarios

For author controls, see the [scenario workflow](../../../docs/guide/testing-your-story.md#share-and-restore-a-debugging-scenario).
`AuthorScenario.Export(session, extensionIdentity)` returns bounded version-2 UTF-8 JSON;
`Import(story, bytes, extensionIdentity)` constructs a separate candidate and validates the full
timeline, including redo, before restoring the requested cursor. `AuthorScenarioImport` exposes the
candidate, whether it was adopted to different source, and replay differences. Neither API mutates
an existing session or does file I/O.
In-place continued sessions cannot be exported: their event baseline may include history from a
previous source version and cannot be reconstructed from the current source alone.

The host supplies its trusted compiler/extension compatibility identity (for built-ins,
`CompilerOptions.Default.CompatibilityId`); compiled stories also need a content fingerprint.
The scenario stores story ID/version/fingerprint, the explicit extension identity, and the
`author-replay-v3` protocol plus engine package version (informational version excluding build metadata).
No extension is discovered or loaded from a file. Custom hosts must version extension behavior
honestly and keep callbacks deterministic and side-effect-free.

Replay evidence hashes typed events, all declared inspection state, styled passage/choice
presentation and the visible frame at both the cursor and end of redo. Evidence is a drift check,
not authentication; no recorded events or state are applied from the file.
`adoptDifferentSource: true` permits a different source fingerprint/version **within the same story ID**
while still requiring engine/extension compatibility. It revalidates/replays, reports differing
source/current/end evidence, and returns a run tied to the new story. Even unchanged evidence cannot
prove semantic equivalence of positional choices. This is an explicit new scenario, not migration.

`StoryHistory.Restore(story, playerBytes).ForkAuthor()` first enforces ordinary save compatibility
and full redo validation, then retains the normal start, character, seed, choices and cursor in an
independent synthetic session. Each forked choice is the current choice that restore matched by outcome
identity, not the saved positional key, so inserted or removed siblings cannot fork a different branch.
If restore matched an outcome the current story no longer offers at that point (for example a retagged
hub storylet), the fork fails instead of diverging. Histories continued from a checkpoint also cannot
be forked. Normal save bytes, rules and slots are untouched.

Value batches require every collection, including `textVariables` when empty; replay evidence includes
empty text-variable state. Previous scenario formats are unsupported, not migrated.
The format rejects unknown members/commands/versions, duplicate JSON keys, null collections and
invalid character/setup/command IDs. Limits: 64 MiB per scenario file (about two million commands),
512-character identifiers, JSON depth 32, 32-bit integer values and unsigned 64-bit seed.
Stat values and inventory quantities must be present explicitly; missing numeric members are not zero.
Character names retain the normal 80-character bounds. Export with pending redo replays it before
writing evidence. Import reexecutes commands; it does not restore arbitrary mutable engine internals.

### Live editing and author navigation

For controls and author-facing behavior, see the [live-editing walkthrough](../../../docs/guide/testing-your-story.md#change-state-without-starting-over).
The API contract is:

`Edit(AuthorSetup)` applies an absolute-value batch to the **current** state, using the same
declared-ID validation and event-producing domain setters as setup. Unlike initial setup,
it runs normal triggers/leveling against existing rising-edge memory after the complete batch.
`Results` records before/actual-after values and all consequence events, with kind-prefixed
field keys (`flag:`, `var:`, `faction:`, `stat:`, `inventory:`) to distinguish character IDs
from other editable fields.

Presentation refresh does not enter the scene, duplicate visits/effects or roll dice.
Steps up to and including the scene's last executed effect batch or entry check keep their
recorded text, branch decisions, notes and check continuation; refresh emits no new decisions
for them. Steps after that point reevaluate against edited state: text, block conditions,
diverts, choices and hub storylet eligibility. Incoming transition notes remain visible.
Refresh rejects reaching an effect or check that did not run, and an edit leaving no live
continuation; use fresh-world setup instead.

`Jump(target)` uses normal scene entry on the existing session, unlike `JumpFresh`.
The runtime rejects ended-session edits/jumps rather than clearing `IsEnded`.

`Commands` is a typed author-only sequence of `AuthorChoice`, `AuthorEdit` and `AuthorJump`;
in an ordinary session, validated setup/character/seed/start remain its origin. An in-place
reload makes the displayed scene and its preserved pre-entry state a new command baseline.
`Cursor`, `Back()` and `Forward()` rebuild the applied prefix. Appending after Back drops redo
only after successful reconstruction. Every edit, jump and navigation uses a separate candidate;
failures preserve state, events, frame, decisions, cursor and redo. Player undo and saves are not
affected.

### Guarded author reload

`var candidate = author.Reload(newStory)` returns an independent candidate; it
never mutates `author`. It first replays the applied command prefix and verifies:

- Compatible declarations, creation, rules and triggers, including Talemark-inferred
  flags/variables. Custom predicates/rules/modifiers require trusted rebuild/restart.
- Structural equality of every previously consumed scene, not merely surviving
  `c0` positional keys, plus the selected rendered label/key and generated hub
  choice's target/title/eligibility metadata. Current target body edits remain
  allowed. This deliberately rejects earlier prose changes too.
- The same pre-entry event prefix, hence the same event-folded state, seed/RNG
  position, pending transition notes and captured trigger-edge memory.

Engine data is compared structurally (including polymorphic AST nodes and
collections); collection order is conservatively significant. The new scene then
enters **once**. Its effects/check results may change intentionally. Decisions are
rebuilt; no stale traces are adopted. Applied edits/jumps are replayed explicitly;
commands are never inferred from folded state.

If replay no longer reaches the displayed scene, continuation is allowed only
when the scene still exists and the active state fits the candidate. Existing
variables, flags, items, factions, characters, ruleset, creation settings, seed
and randomness configuration must remain compatible; adding variables, flags
or items is allowed. The pre-entry event state and trigger memory are retained,
then the displayed scene is entered once against the candidate. Its current
passage and choices are rebuilt without duplicating earlier visits, rolls or
trigger firings. The timeline resets at that scene: Back can undo new choices
to the continuation point, but cannot go before it.

When positioned back in the timeline, reload uses only the applied prefix and
drops the redo branch. If continuation is incompatible, there is no entry
boundary, or candidate execution fails, reload throws and leaves the active run
unchanged. `AuthorReloadException` distinguishes reconstruction incompatibility
from a candidate runtime failure that can be repaired and retried. Fresh-jump
recipes are replayed as such.

`ValidateReloadSchema(oldStory, newStory)` exposes the declaration guard before a
run exists. `AuthorSetup.Validate(story)` returns a copied/revalidated setup without
scene entry. Hosts remain responsible for requiring explicit restart for other
configuration changes and for serialized candidate adoption. None of this affects
player saves. Checkpoint recipes include applied edit/jump commands and retain the
original pre-entry evidence even when live edits follow that entry.

Text modifiers in all compiled bodies/choice labels (including hidden/nested
branches) must be engine-owned built-in instances before reconstruction starts.
Names and delegate-wrapper types do not establish provenance; custom callbacks
and same-name replacements require trusted rebuild/restart, without executing
those callbacks during the reload attempt.

### State inspection and execution explanations

Enable decision recording explicitly; ordinary player and author sessions do not
record by default:

```csharp
var author = AuthorSession.Create(story, new SceneId("finale"),
    captureDecisions: true, seed: 42, character: selection);
var inspection = author.Inspect();
var guide = inspection.FindCharacters("guide").FirstOrDefault();
var hidden = inspection.FindDecisions(kind: DecisionKind.Choice)
    .Where(d => d.Outcome == DecisionOutcome.Excluded);
```

`Inspect()` returns a stable read-only snapshot of all declared characters
(identity, base/effective stats, inventory), factions/tiers, flags including
false values, variables including zero, all scene visit counts, fired-trigger
history, seed/roll count and events. Its typed lists support normal LINQ
filtering; character and decision searches use ordinal case-insensitive matching.
Inspecting/searching does not reevaluate branch predicates. Effective stats use
the ruleset's normal getters; custom modifiers must remain side-effect-free.

`DecisionsCaptured` distinguishes unavailable recording from an empty trace.
Each `RuleDecision` records its kind, subject (scene/choice/trigger ID or local
entry/divert index), scene, outcome/reason and event offsets. Applied effects
and resolved checks occupy `[EventStart, EventEnd)` in the **same snapshot's**
`Events`; pure decisions have equal offsets. Trigger passes, hub priority/rank
and limits are included where relevant. Never present a historical condition
result as a fresh evaluation against later state. A fresh jump replaces the
timeline; old inspection objects remain unchanged.

For hub offers, an unavailable scene with `shown` records `Offered` /
`ConditionFalse` when it enters the menu, or `Excluded` / `HubLimit` when the
limit drops it. Duplicate shown offers are `Excluded` / `Duplicate`. Hidden
unavailable offers remain `Excluded` / `ConditionFalse`.

The expression tree retains the evaluator's actual operand/results, including
effective stat values. A null expression result means **not evaluated**, not
false. Short-circuit branches, later diverts and choices suppressed by an entry
check are explicitly skipped without executing their predicates. Named C#
predicates are opaque: their name and actual result are available, not invented
internals. No extra calls are made for explanations.

Hub explanations distinguish tag/self/once exclusion, false requirements,
duplicate IDs, stable priority ordering and hub-limit exclusion. Requirements
are evaluated before ranking/limiting, as in normal selection. Explicit diverts
still bypass storylet eligibility; observing them does not introduce new gates.
Block conditions, choice requirements, immediate diverts, check difficulty/results
and outcome effects, trigger priming/edges/cascade effects are observed at their
actual engine boundaries. Prose, menu-label and effect expressions are recorded when they execute division
by zero, but this is not a trace of every substitution or effect arithmetic
operation. Scene decisions use stable step IDs, not collection indexes;
`AuthorInspection.SourceFor` resolves their compiled source spans. Trigger/storylet subjects keep their IDs.
The debugger displays the location and expression trace without reevaluating expressions or conditions.

Recording follows successful author candidate replay: `Choose`, `JumpFresh`
and checkpoint `Reenter` preserve the recording setting, with no duplicated
append-only traces from earlier rebuild attempts. Failed candidates leave the
previous decisions/state intact and throw their error. Continuation retains decisions made before
the current entry boundary and records the new entry separately. This is opt-in in-memory
diagnostic data, not persisted in player saves or scenario files.

Custom hosts can pass an `Action<RuleDecision>` through the five-argument
`StorySession` constructor. Callbacks are synchronous, must not mutate/reenter
the engine, and their exceptions propagate.

## History and saves

`StoryPlaythrough` owns the active `StoryHistory` for host-driven navigation and coordinates persistence
when configured with an `ISaveStore`. `StoryHistory` remains the history primitive: `Choose`, `Back`,
and `Forward` maintain a linear undo/redo cursor; choosing after Back discards redo. Rebuilding fresh
sessions restores trigger edge state and deterministic dice, not just event-backed state. Manifest
`undo: false` disables navigation, not persistence.

`Save()` returns bounded compressed MessagePack bytes. `StoryHistory.Restore(story, bytes)` creates and
validates a separate candidate, including redo choices when replaying. Only replace an active history after this succeeds.
The version-5 format includes story ID/version, SHA-256 source/extension fingerprint, seed, choices,
cursor, character selection, compact replay evidence, a pre-entry checkpoint and the earlier
rendered transcript. Fixed-protagonist stories use a null character; creation stories require a
valid selection. Format 4 remains readable with its replay-only compatibility rules. A version-5
save first tries compatible replay; after an incompatible update it can preserve past state and
continue at a new undo boundary. `Continuation` reports that boundary, discarded redo and notes.
See [Save format](../../../docs/developer/save-format.md#compatibility) for the rules and limits.
`Save(CaptureSummary(DateTimeOffset.UtcNow))` embeds optional scene/title, capture time and
effective character-name metadata in the same atomic payload. `Save()` without metadata omits the
summary. Malformed summary values do not prevent otherwise-valid replay restoration.
`SaveCatalog.ListEntriesAsync` parses bounded payloads without replay, returning missing/unreadable
details explicitly. `StoryHistory.ProgressKey` and each entry's matching key hash the canonical
replay payload and any base, excluding summary, current checkpoint and rendered transcript.
`RestoredProgressKey` also identifies a successfully
loaded original slot until the timeline changes, including after loading into a changed story. The player
checks those keys against actual persisted slots before replacing a session; timestamps do not
influence load protection.
The save limits are 512 MiB compressed, 1 GiB decoded and 512 characters per choice key. These
reject damaged files; playthrough length is not limited. Unsupported formats and incompatible stories fail
explicitly. Saves are never migrated.

Built-in compiler options provide a compatibility identity. Custom C# hosts must set
`CompilerOptions.CompatibilityId` and change it whenever registered extension behavior changes;
otherwise saving is disabled. Extensions must themselves be deterministic. A matching source fingerprint
cannot prove an arbitrary delegate is deterministic.

Skill-check dice are keyed by the check's scene/actor/skill/source-order identity and the visit of the
scene evaluating it. Difficulty, outcomes and surrounding prose do not change a check's identity.
Re-entry gives the check a new execution key; repeated evaluation in the same visit reuses the recorded
event. `RollCount` is display-only and does not influence any roll. Each future random site will use its
own identity with the same mechanism. This contract intentionally changes existing seeded results once; replay
evidence version 4 rejects saves made before the change, with no migration.

`Saves/ISaveStore` lists, reads and writes named slots scoped by story ID. Writes refuse replacement by
default. `FileSaveStore` stores desktop files under per-user local application data (`Talewright/saves`),
using uppercase hexadecimal UTF-8 slot names (distinct even on case-insensitive filesystems)
and hashed story directories. Replacements use a flushed same-directory temporary
file and atomic rename. Failed reads/writes throw explicit errors; the store never interprets or migrates
the save payload. Names are limited to 64 UTF-8 bytes, without control characters or surrounding spaces.

`ISaveStore.ReadQuickAsync(storyId)` / `WriteQuickAsync(storyId, data)` address one separate checkpoint,
with atomic unconditional replacement. Missing reads throw `FileNotFoundException`; invalid data and
storage failures remain explicit. Custom save-store implementations must supply these methods.
Named `ListAsync` omits the checkpoint. `SaveCatalog.ListEntriesAsync` combines both kinds into one
list using `SaveEntry.IsQuick` and `DisplayName`, and reads metadata without replay.
Desktop storage uses `quick.twsave` beside hexadecimal named-slot filenames (so names such as
`quick` or `Quick Save checkpoint` cannot collide). IndexedDB uses the reserved `\0quick` key,
which contains a control character and cannot pass named-save validation.
The replay format is identical for both kinds; neither storage key nor display name establishes
story compatibility. Failed replacements preserve the existing checkpoint.

`ISaveStore.ReadAutosaveAsync(storyId)` / `WriteAutosaveAsync(storyId, data)` address one
additional, separate recovery slot. Replacements are atomic, and failed writes preserve the last
committed autosave. Named `ListAsync` omits it; `SaveCatalog.ListEntriesAsync` lists it after the
Quick Save checkpoint as `SaveEntry.AutosaveSlot` (`IsAutosave`). The player uses it for an explicit
Resume prompt and as a read-only Saves list entry. Desktop storage
uses `autosave.twsave`; IndexedDB uses the reserved `\0autosave` key. Custom `ISaveStore`
implementations must provide these methods as well.

## Character initialization

For stories with `StoryDefinition.Creation`, supply a validated `CharacterSelection`
to `StoryHistory` or the `character` argument of `StorySession`. Missing/illegal
choices throw before creating a session; fixed-protagonist stories reject unexpected creation
input. Selections are snapshotted. `CharacterIdentityChanged` and ordered
`StatChanged` events precede scene entry. The static world stays unchanged;
`IGameStateView.GetCharacterDefinition` returns the effective identity. Initial
trigger priming uses the fully initialized character, preserving rising-edge
semantics rather than treating creation as an in-story stat change.
