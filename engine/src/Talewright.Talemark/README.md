# Talewright.Talemark — the Talemark compiler

Turns a story folder (`story.talewright.yaml` + any number of `.tale` files) into a typed `StoryDefinition`, or a list of
diagnostics with file, line and column. This is the **only** project that parses text, and it runs once per load.
The compiler's assembly and namespace are `Talewright.Talemark`; it ships inside the
`Talewright` package, not as a separate package (see [C# extensions and packages](../../../docs/developer/csharp-extensions.md)).
The syntax itself is specified in the [Talemark syntax reference](../../../docs/reference/talemark-syntax.md).

```csharp
var result = StoryCompiler.Compile(StorySource.FromDirectory("samples/LostRelic"));
if (!result.Success)
{
    foreach (var d in result.Errors) Console.WriteLine(d);   // chapters/01-camp.tale:12:5: error TW2002: Unknown scene 'camp.hubb'.
    return;
}

var session = new StorySession(result.Story!);
```

The root `story.talewright.yaml` keeps core settings under `game:`; world declarations sit at the root.
Folder loading has no file-count or size limit, but rejects symbolic links inside the story and paths
deeper than 64 directories. ZIP loading limits text to 100,000 source files, 256 MiB per file and 1 GiB
in total, checked against the bytes actually read. These guard against ZIP bombs, not story size. Images are not counted toward those limits; each
image read stops at its declared entry size. Neither source kind is trusted.
The root manifest, supporting `.talewright.yaml` fragments and `.tale` files are loaded as text;
images have a separate path catalogue. Unrelated files are not published as story content.
Story YAML is validated before node construction: anchors and aliases are rejected, and nested
collections are limited to 64 levels. Compiler diagnostics and library-list titles include the
source location when this validation fails.

## Pipeline (`StoryCompiler.Compile`)

1. **Manifest.** `StoryYamlReader` reads `story.talewright.yaml` (YamlDotNet node model, so error positions are exact and
   nothing depends on reflection). Builds the ruleset (`base` → factory from `CompilerOptions.Rulesets`, then
   `disable`, then `stats`), characters, items, factions, flags, vars and triggers.
2. **Syntax.** `TaleSyntaxParser` splits each file once into scenes and classified lines without story symbols
   (see [File and scene syntax](#file-and-scene-syntax)). Both steps below read the same syntax; no file is
   parsed twice.
3. **Declare.** `TaleDeclarations` walks every file's syntax for scene ids and actual effect blocks (`~` lines,
   choice effect clauses and attached outcome effects); the expression lexer collects assignment targets from
   those blocks and manifest effects. Comments, prose and choice labels do not declare flags/vars. Forward
   references across files are allowed.
4. **Bind.** `TaleBinder` binds each file's syntax line by line (files in path order). Prose goes through `InlineParser`;
   conditions, substitutions and effects through `ExpressionParser`. `SceneDefinition.Steps` preserves source
   order, effect batches and nested conditions. Every step has a deterministic source-position ID and half-open
   UTF-16 source span; choice keys remain `c0`, `c1`, ... in source order.
5. **Validate.** `StoryValidator` checks final choice blocks, explicit choice targets, dead ends, unreachable
   steps, hubs and reachability. Shared `SceneSteps` walks describe possible flow without evaluating game state.
6. **Assemble.** If there were no errors, build the `StoryDefinition`. Warnings never block compilation.

## File and scene syntax

`TaleFileSyntax` keeps the original file text and a span for every line; nodes never copy source text. It owns
lines before the first scene (`Preamble`) and their TW3001 diagnostics. Each `TaleSceneSyntax` owns its `===`
header and every following line up to the next header or EOF, including comments, blank lines and unclosed
blocks, so recovery never crosses a scene boundary. Scene lines and scene diagnostics use offsets and line
numbers relative to the header; `FileOffset`/`FileLine` are the only mapping to file positions. Editing one
scene therefore leaves other scenes' line syntax unchanged.

`TaleLineKind` records the line-level grammar: blank, comment, header or misplaced metadata, block
`{if}`/`{else}`/`{/if}`, speech, effects, choice, divert, `:::` fence and outcome lines, otherwise prose.
Classification depends only on the text and the position of the line in its scene header.

Metadata, speech, effects, divert and `{if}` lines also record their parts (`TaleLinePart`): the head (metadata
keyword, speaker or block keyword) and value spans. Parts live in a per-scene side table so prose, blank and
comment lines stay small. Lines with a structural error are marked `IsInvalid`; lines inside a condition nested past
the limit are marked `IsSuppressed`. The binder gives either kind no further meaning.

Choice, `::: skill-check` and outcome lines record clauses (`TaleClause`) instead: label, `(requires …)`,
effects, divert, the skill-check spec with its actor/stat words and `dc` expression. An invalid choice line is a
dropped choice; duplicate clauses, trailing text and bad divert targets are reported but keep it. Comment lines and
`success:`/`failure:` lines after an accepted check, plus blank lines and the closing `:::` inside a block, are
marked `IsAttached`: the check binds them, and the next unattached line ends the check.

The parser follows these responsibilities in separate partial files:

- [TaleSyntaxParser.cs](Parsing/TaleSyntaxParser.cs) handles file/scene splitting, line classification and shared
  parsing helpers.
- [TaleSyntaxParser.SceneState.cs](Parsing/TaleSyntaxParser.SceneState.cs) owns the per-scene state, line description
  and shared span/diagnostic helpers.
- [TaleSyntaxParser.Metadata.cs](Parsing/TaleSyntaxParser.Metadata.cs) handles metadata and hub selectors.
- [TaleSyntaxParser.Blocks.cs](Parsing/TaleSyntaxParser.Blocks.cs) balances inline condition blocks.
- [TaleSyntaxParser.Choices.cs](Parsing/TaleSyntaxParser.Choices.cs) parses choice clauses.
- [TaleSyntaxParser.SkillChecks.cs](Parsing/TaleSyntaxParser.SkillChecks.cs) parses skill-check specs and outcomes.

Ownership:

| Syntax (`TaleSyntaxParser`) | Binding (`TaleBinder`) |
| --- | --- |
| Line splitting, scene ownership, line kinds and spans | Steps and block-condition frames |
| Head and value parts of metadata, speech, effects, divert and `{if}` lines | Expressions, prose and divert targets bound against symbols |
| Choice and outcome clauses, skill-check spec words and `dc` span, outcome attachment | Skill-check actor, stat and `dc` binding; each unresolved part is reported |
| TW3001 text before the first scene, TW1008 invalid scene ids (headers and divert targets) | Diagnostics that need symbols or step context |
| `{if}`/`{else}`/`{/if}` balance, unclosed blocks, nesting limit and suppression | |
| Misplaced, duplicate and malformed metadata values; malformed speech; missing divert targets | |
| Malformed choices, skill-check specs and blocks; missing and misplaced outcomes | Dropped-choice bookkeeping, which needs condition frames |
| Symbol-independent source classifications (`TalemarkClassifier`) | |
| | Analysis tokens for hover and preview, emitted from line kinds and spans |

Expressions stay as spans and are parsed and bound by `ExpressionParser` during binding. Prose and
images stay as spans parsed into runtime templates by `InlineParser` during binding. The syntax classifier reuses
the inline parser's tokenization and formatting-pairing path to return source ranges, kinds and modifiers without
binding story symbols. `TaleBinder` binds syntax to the existing model; `TaleDeclarations` collects story-wide
symbols from the same syntax before any file is bound.

`StoryAnalysis.Classifications` computes and caches these classifications on first access from the snapshot's
already-parsed syntax, including manifest-recovery snapshots. Ordinary analysis and cached edits do not run an
unused classification pass. Diagnostic-only copies share the cached result. For directly cancellable file
classification, use `TalemarkClassifier.Classify(file, text, cancellationToken)`.

Step IDs are `step:<line>:<column>` file positions, created during binding, so they change when lines move.
Saves don't store them; they are runtime and tooling identities (executor caches, author inspection,
debugger map matching). Edit-stable IDs are being evaluated in
[#492](https://github.com/squid-farm/talewright/issues/492).

## Accepted source provenance

Successful `CompilationResult.SourceMap` pairs the immutable input `StorySource` snapshot with a
`SceneId` to `SceneSourceRange` map from the existing parser. Ranges use inclusive 1-based whole lines:
declaration through the line before the next declaration, or EOF. Inter-scene comments/blank lines
belong to the preceding scene; a terminal newline creates an empty final line. Line counting uses
`String.ReplaceLineEndings`, matching parsing and the debugger display.

Errors produce no accepted map. Manually constructed results/C# story models may also have no map;
consumers must report absent provenance, not infer it from IDs or reparse source independently.
The map stays outside `StoryDefinition` and does not affect fingerprints, runtime execution or saves.
It is separate from the step-level spans carried by `SceneDefinition.Steps`.

## Diverts and hub offers (Preview)

Preview: these types may still change. `StoryDiverts.From(story)` lists every divert (`->`) and hub offer
in a compiled story, so tools don't walk scene steps themselves. It uses the same reachable-steps walk as
`SceneSteps.Targets`: lines that can never run (TW3012) produce no divert, and a conditional divert is listed
whatever its condition.

- **`StoryDivert`**: from-scene, target (a scene or END), `DivertKind` (scene divert, choice, choice skill
  check outcome, entry check outcome), source order and, for choices, the choice key, label template (none
  for a textless choice), `requires` and `shown`. `ChoiceShown` is null for non-choice diverts and choices
  without `shown`. Its enclosing block `{if}`s are kept as compiled expressions.
  `Condition` exposes their formatted parts, a combined Talemark expression and the state reads in first-use
  order. An `{else}` part is formatted as a negation. Conditions are described, not evaluated.
  The id is the scene, the step id of the divert's line and `success`/`failure` for a skill check outcome,
  e.g. `camp/step:12:1/success`; like step ids, it changes when lines move.
- **`HubOffer`**: a hub scene to each other scene matching its tags, ignoring `@hub-limit`, with the hub's
  tag query. `Condition` describes the offered scene's `@requires`; `Shown` carries its `shown` definition;
  `Once` reports whether it has `@once`. A hub that always diverts before reaching its choices offers nothing.
  The id is `hub/hub:offered`,
  e.g. `camp/hub:camp.well`.
- **`StoryCondition`**, **`StoryStateRead`** and **`StoryStateReadKind`**: `Parts` keeps the conditions
  separate; `Text` combines them with `and` while preserving grouping. `Reads` lists distinct references
  to stats, standings and tiers, flags, number and text variables, character names and pronouns, faction
  and item names, held items, visited scenes and named predicates. A named predicate is marked opaque
  because its C# implementation cannot be inspected.

## Story map (Preview)

`StoryMap.Build(story)` returns the map for a successfully compiled story. `Nodes` contains every scene
in declaration order followed by END; each node includes its id, title, tags and reachability.
`Diverts` and `HubOffers` reuse the compiler's shared map data and include the conditions described above.
Reachability follows diverts and hub offers only. It does not evaluate conditions or decide whether a
player can meet them. `Connections(sceneId)` returns both incoming and outgoing connections for a scene:
outgoing diverts precede hub offers, while incoming connections follow source-scene declaration order and
then each source's divert and offer order. A self-divert appears in both lists, END remains an outgoing
target, and an unknown scene id returns empty lists.

## Scene details (Preview)

`StoryMap.SceneDetails(scene)` returns Preview details for a `SceneDefinition` from a successfully compiled
story. For a scene node, resolve its `SceneId` against that same story and pass the resulting scene; END has
no scene details. The API takes a scene object rather than a free-form id, so it has no unknown-id case.

The result includes title, tags, `@requires`, `@once`, `@priority`, hub settings, ordered prose templates,
effects with enclosing `{if}` conditions and entry check or choice skill check outcomes, plus choices and
entry checks. Choice labels and prose remain compiled templates; nothing is rendered or evaluated.
Speakers are unique in first-seen order. Block conditions are described, not evaluated, and an `{else}`
context is formatted as a negation.
Condition text and state references use Talemark string escape rules, including escaped literal braces.

## Story images

`StoryImageResolver` is the shared path-only image lookup. It takes a `StorySource`, a path relative to
`images/`, optional alt text, the reference's source location, and a `DiagnosticBag`. It returns a
`ResolvedStoryImage` with a story-root-relative path and effective alt text, or null with an error.

Paths match case-sensitively; explicit extensions recognize PNG, JPEG and WebP regardless of extension casing,
but the filename must still match exactly. Extensionless paths try `.png`, `.jpg`, `.jpeg`, then `.webp`,
warning and listing matches if ambiguous. Absolute paths, parent traversal, backslashes, web addresses, empty
path segments, query strings and fragments are rejected. No files are downloaded.

Missing, empty or whitespace-only alt text warns and uses the filename without its extension,
replacing runs of non-letter, non-digit characters with a space and trimming the result.
Case and camelCase are preserved: `old_map-v2.png` becomes `old map v2`, and `oldMap.png` becomes
`oldMap`. Names with no letters or digits become `Image`. Author-written literal alt text is preserved after escape decoding. Alt
that contains a template is parsed with the prose template language and rendered later. All diagnostics point
to the reference.

Ordinary compilation, `talewright validate` and editor analysis use this resolver for well-formed image calls.
Compiled `MediaTemplate` nodes store the selected story-root-relative path and either that literal alt or the
alt template. Editor completion also reuses the resolver's safe-path catalogue. Lookup diagnostics
point to the path's authored opening quote, and malformed calls receive only parser diagnostics. The
resolver never reads image bytes or checks image sizes; loading and displaying images is the Player's job
(see [Talewright.Player](../../../player/src/Talewright.Player/README.md#image-host-coverage-and-ownership)).

## Files

| File | Contents |
|---|---|
| `Compilation/StoryCompiler.cs` | The pipeline above. |
| `Compilation/StorySource.cs` | Path → text map. `FromDirectory`, `FromZip(stream)` (strips one wrapping folder), `TaleFiles` (sorted), `ReadTitle()`. |
| `Compilation/StoryImageResolver.cs` | Safe, path-only image lookup and alt-text defaults; see [Story images](#story-images). |
| `Compilation/CompilerOptions.cs` | `Predicates` (`@Name`), `Modifiers` (`#mod`), `Rulesets` (name → factory; defaults `rpg` and `none`). Also `CompilationResult` (`Story`, `Diagnostics`, `Success`, `Errors`, `Warnings`). |
| `Compilation/StoryValidator.cs` | Whole-story structural checks (TW3xxx). Reachability is skipped when there are errors so one bad divert doesn't produce a wall of warnings. |
| `Parsing/StoryYamlReader.cs` | `story.talewright.yaml` → manifest + world. Unknown keys are errors (TW4006). |
| `Parsing/TaleSyntaxParser.cs`, `Parsing/TaleSyntax.cs` | Symbol-independent file/scene syntax: line splitting, scene ownership and line kinds with scene-relative spans. |
| `Parsing/TaleBinder.cs` | Binds file syntax to scenes and steps. Handles `===`, `@directives`, `~` effects, `*` choices (+ `requires`, effects, checks, divert), `->` diverts, `::: skill-check` blocks, `{if}/{else}/{/if}` blocks, speech lines, paragraphs, and `\{` escapes. |
| `Parsing/InlineParser.cs` | Prose → `TemplateInline`s. Directly tokenizes reader-text escapes, inline constructs, line breaks and formatting, then folds inline conditions; `SourceText` maps offsets back to line/column. |
| `Parsing/ExpressionParser.cs` | Recursive descent with type checking: conditions (`player:str >= 12 and player has rope`), numbers, substitutions (`player:first-name#possessive`), effects (`player:hp -= 2`). |
| `Parsing/Lexer.cs` | Tokens for the expression parser. |
| `Parsing/StorySymbols.cs` | Declared names (stats, characters, items, factions, flags, vars, scenes) for resolution. |
| `Model/StoryDefinition.cs` | The compiled story: `StoryDefinition`, `SceneDefinition` (an `IStorylet` with ordered `Steps`; `Choices` is derived), `ChoiceDefinition`, `CheckBranch`, `CheckOutcome`, `DivertTarget` (incl. `End`). |
| `Model/SceneStep.cs` | Ordered scene steps (prose, effect, `{if}` branch, choice, divert, check), each with a stable `step:<line>:<column>` ID and source span, plus the shared `SceneSteps` walks for successors and reachability. |
| `Model/StoryDiverts.cs` | Preview: `StoryDiverts`, every divert and hub offer in a story. |
| `Model/StoryCondition.cs` | Preview: formatted conditions and unique state reads for diverts and hub offers. |
| `Model/StoryMap.cs` | Preview: public read-only story map API with nodes and reachability. |
| `Model/StorySceneDetails.cs` | Preview: compiled metadata, prose, effects, choices, entry checks and speakers for one scene. |
| `Diagnostics/Diagnostic.cs` | `Diagnostic`, `DiagnosticSeverity`, `SourceLocation`, `DiagnosticBag`. |

## Diagnostic codes

`TW1xxx` syntax, `TW2xxx` references and types, `TW3xxx` structure, `TW4xxx` story.talewright.yaml. The full table is in
the [error code reference](../../../docs/reference/diagnostics.md). To find where a code is raised: `grep -rn TW2002 .` from this folder.

## Semantics worth knowing

- A scene runs in source order: each line sees only the lines above it, a block `{if}` is decided once, and a
  reached `->` leaves immediately. Every choice and choice-check outcome needs its own `-> target`; there is no
  scene fallback.
- A line starting with `*` is a choice only if followed by a space, tab or `[`, so `*emphasis*` at the start of a
  paragraph is still prose.
- Compare a faction standing with a number through `faction:explorers-guild:standing`; compare its tier with `faction:explorers-guild:tier`.
