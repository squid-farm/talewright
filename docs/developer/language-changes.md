# Language-change checklist

Use this checklist when proposing any Talemark syntax, including images or formatting.
The [operator registry](../reference/talemark-operators.md) is the source of truth for existing
meanings and the difference between implemented and decided syntax.

## Numeric compatibility

New numeric behavior belongs to Talemark 2. The omitted-version default remains Talemark 1 until
[#829](https://github.com/squid-farm/talewright/issues/829), and Talemark 1 support continues through
Talewright 1.x. Talemark 1 keeps its existing int32 expression and state behavior, including
truncation toward zero for division, zero for division by zero, saturation at each arithmetic
operation, variable and stat saturation, legacy inventory wrapping, and legacy replay events.
This rule freezes behavior, not shared implementation: shared code may change for maintenance or
regression fixes as long as Talemark 1 behavior and replay evidence remain unchanged.

Reject a construct that is new to Talemark 2 when it appears in a Talemark 1 story. Its diagnostic
must be actionable and direct the author to `game.talemark: 2`.

## Before implementation

- [ ] If the change alters the meaning of existing stories, adds a version-specific branch, or retires
  a version, follow [breaking and retirement changes](breaking-changes.md).
- [ ] Read the [naming conventions](naming-conventions.md); keep author-facing
  spelling consistent and resolve any conflicting issue wording before coding.
- [ ] State the author task in plain English, with one small canonical example.
- [ ] Check the registry. Reuse an existing sigil only for its existing meaning:
  `:` accesses properties, `#` manipulates a value into text or formatted text and chains left to right,
  `.` groups words inside a name.
- [ ] If proposing a new sigil, explain why the existing ones cannot express the task clearly.
  List its contexts, arguments, boundaries and any conflict with prose or existing syntax.
- [ ] Record rejected alternatives and why they lose. Include at least the best existing-sigil
  alternative; do not silently settle an unresolved project decision in code.
- [ ] Define precedence and associativity, or say that the construct is structural.
- [ ] Use bare names with the shared identifier character set and double-quoted reader text.
  Specify how commas and the backslash escapes work. Include apostrophes, embedded quotes,
  literal backslashes and literal braces in examples.
- [ ] For each modifier, define accepted argument values, omitted/default behavior and error cases.
  Values belong to that modifier, not to a global reserved-word list.
- [ ] Place the construct in a [construct family](../reference/talemark-operators.md#construct-families-and-argument-slots)
  and give every argument a slot kind from that section, such as name, expression, literal text or
  reader text. If a slot accepts substitutions, it is reader text; never infer the kind from the
  argument's content.
  For a callable, complete the [callable construct contract](../reference/talemark-operators.md#callable-construct-contract)
  and follow its shape guideline, or justify the exception.
- [ ] Define errors and source ranges for malformed, incomplete and obsolete spellings.
  From 1.0.0-preview.1, syntax changes within a major version must be additive. An additive change
  reserves no character or word that existing prose may already use, and existing stories compile
  the same way. A breaking change within a major version is allowed only for a severe defect and
  requires a project-lead decision, advance notice, an explicit version bump, an error that names
  the replacement and migration guidance. See the
  [compatibility freeze](../../CONTRIBUTING.md#compatibility-freeze).
- [ ] State the major-version boundary. Compatibility guarantees hold within a major Talewright
  version. A deliberate major-version break does not require a severe defect, but must be part of a
  deliberate major release with a project-lead decision, advance notice and migration guidance. The
  severe-defect exception within a major version retains its decision, notice, explicit version-bump
  and migration requirements. Detectable incompatible inputs must fail with an actionable message;
  failed loads must preserve the active session and original save bytes.
- [ ] Show that existing stories and saves are unchanged: the shipped samples compile with the same
  diagnostics and the golden save tests pass without updating their fixtures.
- [ ] Check identifier collisions, hyphen/subtraction ambiguity and interactions with nested
  conditions, formatting and quoted delimiters.
- [ ] Identify any decided-but-unimplemented prerequisite. Agree on a scoped issue with the
  project manager rather than expanding a syntax slice into resolver, runtime or presentation work.
- [ ] Keep the change reviewable. Split oversized issues with the project manager before coding.

### Syntax principles

1. **Authors first.** Optimize for onboarding new authors and for stories that stay readable even
   when they use advanced features. Uniform syntax is not a goal in itself.
2. **Justified, not convenient.** Each form must make authoring easier, not just make parsing easier.
3. **Sentence and call forms can both be right.** Use whichever is easier to type and read, such as
   `player has rope` and `{image("camp.png", "…")}`.
4. **Core syntax grows when stories need it.** Experiments, personal preferences and niche features
   can start as extensions ([#193](https://github.com/squid-farm/talewright/issues/193)). Move them
   into core Talemark once real stories show they're worth it.
5. **Shorthand only for very common formatting.** Shorthand is syntax sugar: lower it to the same
   canonical model as the corresponding `#` manipulator. Everything else is a `#` manipulator
   ([#193](https://github.com/squid-farm/talewright/issues/193)).
6. **Displaying something never changes the world.** Manipulators change how a value is written or
   displayed; effects change the world. Displaying a value never performs or repeats an effect.
7. **A bare reference names the thing; properties give values** (`thing:property`).
8. **Conditions are true or false.** Numbers are never conditions.
9. **One spelling per meaning.** A keyword used in several places is spelled the same everywhere,
   such as `@requires` and `(requires …)`.
10. **Talemark is not Markdown.** Markdown-derived forms survive only if authors use them.
    Text renders as it sits in the file.
11. **Use the [glossary's](../reference/glossary.md) terms** in diagnostics, docs and hover text.
12. **Existing stories keep working within a major version** (from 1.0.0-preview.1). New syntax is
    additive and leaves existing stories and saves unchanged. A breaking change within a major
    version is reserved for severe defects; its old form produces an error that shows the replacement,
    with migration notes. A deliberate major-version break follows the separate release safeguards
    above. Any change that silently alters rendering is called out in the release notes.
13. **Sugar and defaults are different contracts.** See [Sugar and defaults](#sugar-and-defaults).

Proposals that conflict with a principle must name it and say why it should be broken.

### Sugar and defaults

These are different contracts:

- **Syntax sugar** is an alternate spelling for an existing meaning. Lower it during compilation
  into the same canonical model, so later validation, rendering and authoring tools do not need to
  know which spelling the author used. For example, `**{player:first-name}**` and
  `{player:first-name#bold}` both compile to a `StyledTemplate` with `TextStyle.Strong`.
- **A default** is omitted author input. Preserve that absence in the model and supply the default
  only at the boundary that owns its behavior. A textless choice keeps `Label = null`; the player
  presents it as **Continue**. It is not rewritten as an authored `[Continue]` label.

When proposing shorthand, name the canonical model it lowers to. When proposing a default, name
where absence is represented and where the value is chosen. Tests should verify equivalent models
for sugar and preserve the distinction between absent and explicitly authored values for defaults.

### Diagnostics report certain mistakes

Authors are writing while diagnostics appear, so each one must be a mistake we can prove from the
source alone, such as an unknown name, a type mismatch, a missing image file, a scene with no way out
or a line that can never run.

- Trust authored conditions, variables and substitutions to do what the author intends. Do not warn
  because a requirement might fail, a substitution might render empty or a branch might be skipped.
- Do not ask authors to restructure working content only so the compiler can prove it safe.
- Problems that depend on how a playthrough goes are deferred to the planned automated playtester,
  which reports them once a run reaches them. Examples: a scene where no choice is available, a choice
  label that renders empty, an image that fails to display.
- Style preferences, such as naming conventions, are lint rules that are off until a story enables them.

## Ship together

For each surface, implement the change or explicitly explain why it is unaffected:

| Surface | Required review |
|---|---|
| Parser and diagnostics | Lexer, expression syntax grammar, enclosing delimiters, semantic binding, precise positions, obsolete-form replacement messages. `ExpressionSyntaxParser` owns expression grammar; `ExpressionBinder` owns symbol resolution and type validation. Identify which is affected and explicitly call out unaffected surfaces. Keep parser behavior and the registry in agreement. |
| Manifest schema | Name rules and any new data shapes; schema/compiler agreement on valid and invalid fixtures. YAML quoting is a separate layer from Talemark quoting. |
| VS Code semantic tokens and grammar fallback | Compiler-backed semantic tokens provide compiler-accurate coloring. Preserve syntax categories through the LSP codec and register custom token types with language-scoped theme mappings in the extension manifest; generic variable/operator styles can hide structural syntax. Verify rendered styles as well as token ranges. Keep the TextMate grammar lightweight for startup and untrusted workspaces; add a classifier case for new syntax, while a TextMate rule is optional. |
| Language server and shared authoring analysis | Semantic tokens, completion, replacement ranges, hover, live diagnostics, partial/incomplete input, finite argument suggestions and default details. Never execute project code merely to offer completion. |
| Docs and examples | Registry, syntax reference, diagnostics, guides, snippets, shipped samples and test-story fixtures. Label any remaining decided-versus-current gap with its implementation issue. |
| Runtime/player, when affected | Rendering, state changes, persistence, accessibility and host behavior; avoid claiming a parser-only change supplies them. |

Semantic scene tokens probe the section-name scope first, then the function-name
scope for themes that do not style sections. Formatting tokens color only paired
delimiters; the lightweight grammar still supplies bold/italic text styles.
Other custom tokens probe specific scopes before broader equivalents: diverts
use control keywords then keywords, structural markers use control keywords then
keywords, delimiters use embedded then general punctuation, formatting/escapes
use character escapes then character constants, and substitution modifiers use
storage modifiers then storage. Parent-scope rules can already match a specific
scope; the lists make fallback intent explicit. The first applicable style wins,
even when neutral, and theme/user semantic-token rules take precedence.
The installed-editor smoke suite inspects computed foreground colors through an
isolated, loopback-only renderer debugging port, with bracket colors and inlay
hints disabled so they cannot mask missing semantic styles.

### Grammar spellings

Each Talemark spelling lives once, in [`Talewright.Talemark.Vocabulary`](../../engine/src/Talewright.Talemark/Vocabulary/).
That includes expression keywords, reference namespaces, properties, operators, scene and choice markers, inline conditions,
skill-check terms, scene metadata keys, text escape and quote markers, and the `END` target.
The parser turns text into a typed value at the boundary, such as `BinaryOp`, `AssignOp`, `ReferenceNamespace`,
`PronounForm` or `SceneMetadataKey`.
Keep vocabulary members internal by default; expose only the spellings that another assembly's tooling must consume.
Identical characters in unrelated syntaxes, such as Talemark escapes and legacy Markdown, retain separate semantic owners.
After that:

- Binding and analysis switch on the typed value.
- The formatter, completion and messages read spellings back from the vocabulary. Authoring tokens carry an
  `AuthoringTokenKind`, and [`AuthoringSyntaxVocabulary`](../../engine/src/Talewright.Talemark/Vocabulary/AuthoringSyntaxVocabulary.cs)
  supplies shared spellings and descriptions to hover and completion, including examples composed from owned spellings.
  It also provides completion triggers, quoted-content escaping, and formatting for modifier and hub-selector text
  used by authoring tools.
- No code compares against a hand-typed copy.

To add a term:

1. Add its constant to the appropriate vocabulary type.
2. If it selects behavior, map it to an exhaustive typed value (for example `SceneMetadataKey`).
3. Use the constant from parsing through formatting, completion and authoring where applicable.
   Add or update the typed authoring-help entry when the term is exposed in hover or completion.
4. Update the [editor vocabulary cases](../../tooling/vscode-talewright/tests/fixtures/vocabulary.json)
   with a representative source example and an exact syntax-reference example. Add or update a
   [classifier test](../../engine/tests/Talewright.Talemark.Tests/TalemarkClassifierTests.cs) for the
   compiler-backed token kinds. A TextMate rule is optional and should remain a simple fallback.

Identifier characters belong to `IdentifierRules`, and text-modifier names belong to their modifier or registry
(for example `OneManyTextModifier.ModifierName` and `TextModifierRegistry`).

Complementary tests enforce these boundaries:

- [TalemarkVocabularyGuardTests](../../tooling/language-server/tests/Talewright.LanguageServer.Tests/TalemarkVocabularyGuardTests.cs) fails on any string or character literal whose decoded value, as Roslyn reads it, equals a vocabulary spelling.
  - It covers the Talemark, authoring and language-server sources, including authoring-help projections but excluding the vocabulary definitions themselves; built-in modifier names come from the runtime registry.
  - Single-character spellings are checked only in the listed expression, authoring and reader-text parser files,
    not in unrelated path, YAML or Markdown handling.
  - Remaining exemptions name the issue that removes them.
- [ExpressionVocabularyTests](../../engine/tests/Talewright.Talemark.Tests/ExpressionVocabularyTests.cs) checks that every typed expression value has a spelling that maps back, and every lexer symbol produces its declared token. Scene metadata uses an exhaustive `SceneMetadataKey` mapping.
- [EditorVocabularyContractTests](../../engine/tests/Talewright.Talemark.Tests/EditorContracts/EditorVocabularyContractTests.cs)
  checks fixture coverage against the vocabulary and built-in modifier registry, and requires each documented example
  to occur in the syntax reference. The editor's `compiler-contract` target runs it alongside manifest contracts.
- [TalemarkClassifierTests](../../engine/tests/Talewright.Talemark.Tests/TalemarkClassifierTests.cs) owns
  compiler-backed classification behavior. The TextMate grammar tests cover only the retained fallback
  constructs, not compiler-vocabulary parity.

## Verification and review

- [ ] Test canonical examples and invalid inputs, not just token acceptance. Cover quoted punctuation,
  escapes, defaults, modifier order, old spellings and identifier collisions where applicable.
- [ ] Confirm each new diagnostic reports a [certain mistake](#diagnostics-report-certain-mistakes).
- [ ] For each new compiler diagnostic, use a literal code in the compiler source, document its meaning
  in the [diagnostic reference](../reference/diagnostics.md), and add an emitting fixture to
  [CompilerDiagnosticCoverageTests](../../engine/tests/Talewright.Talemark.Tests/CompilerDiagnosticCoverageTests.cs).
  The contract compiles each fixture and checks the actual code and severity; add a valid counterpart and
  precise location checks for the changed syntax. Authoring and lint codes have their own scope and tests.
- [ ] Verify dotted-prefix completion in each relevant symbol category. For example, `weapon.`
  must offer only matching `weapon.*` names, with the correct whole-token replacement range.
  Record gaps and route follow-up tracker changes through the project manager.
- [ ] Run the smallest existing compiler/schema/editor tests that cover the change. Run docs link checks.
  Add broader runtime or E2E checks only when behavior requires them; coordinate shared performance runs.
- [ ] Update the registry status for implemented rules. A documented decision is not evidence that
  its parser support exists.
- [ ] Include the issue, decisions, rejected alternatives, migration examples and exact validation
  evidence in one small PR, then stop for review.
