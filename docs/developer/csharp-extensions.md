# C# extensions and NuGet packages

Story authors don't need any of this. Packages are for C# extensions (custom predicates, rulesets,
effects) and for apps that embed Talewright.

Extensions run as executable code in your host, not in a Talewright sandbox.
Custom hosts and registrations can change or bypass framework boundaries; see
[distribution and runtime safety](../reference/safety.md) before making safety
claims about a customized game.

## Which package?

| Package | Use |
|---|---|
| `Talewright.Player` | The usual choice. Supplied Blazor UI; brings in `Talewright` automatically. |
| `Talewright` | Headless engine, compiler, opt-in RPG ruleset and runtime only. For tooling or a replacement frontend. |
| `Talewright.Cli` | The `talewright` .NET tool. Not a library dependency. |

Both libraries share one version. `Talewright.Player` is a UI library, not a runnable app: your
application still supplies the host (Photino, Blazor WebAssembly, …) and a story library. Hosts,
samples and test helpers are not packaged.

`Talewright` is a packaging shell around the seven headless projects (Core, Graphs, Rules, Narrative,
Rulesets.Generic, Talemark, Runtime). They keep their own namespaces and assembly names, but they are not
published as separate packages.

<a id="older-runtime-compatibility-spike"></a>

## Supported .NET versions

The seven engine libraries and the `Talewright` package target **net10.0 and net11.0**. .NET 10
is the oldest supported runtime; .NET 5/6 and .NET Standard are not targets. Each package
framework group contains all seven assemblies and their XML documentation. Apps targeting .NET 8
or .NET 9 must use an older Talewright package version or upgrade to .NET 10 or later.

This matters only if you embed the headless engine. Authors and players don't need it. The
repository SDK, the supplied Blazor player, the hosts, CLI, debugger, language server and C#
examples all target .NET 11. Browser builds and self-contained downloads carry their own runtime,
so players don't need .NET installed. Building a host from source requires SDK 11; publishing a
standalone game with the downloaded CLI uses a prebuilt runner and does not.

CI runs the normal .NET 11 suite; see [Contributing](../../CONTRIBUTING.md#set-up) for the
commands. Release verification checks both framework groups and their assemblies, and
the package-consumer check compiles against both targets. These checks don't cover every operating
system or architecture.

Microsoft support for .NET 10 runs through November 14, 2028; use the latest patch. See the
[.NET lifecycle table](https://dotnet.microsoft.com/en-us/platform/support/policy).

<a id="compiler-identity-migration"></a>

## Compiler assembly name

The Talemark compiler lives in the `Talewright.Talemark` namespace and assembly
(`engine/src/Talewright.Talemark`). Very early builds called it `Talewright.Tale`; if you have code
from then, change `Talewright.Tale.*` to `Talewright.Talemark.*` and rebuild. There is no
compatibility shim. Some API names keep the shorter form (`TaleBinder`, `TaleFiles`), as do the
`.tale` file extension, the editor language ID `tale` and the grammar scope `text.tale`.

## Install from nuget.org

Releases are published to **nuget.org**; you don't need a GitHub token or a GitHub Packages feed.

```bash
dotnet add package Talewright.Player --version VERSION
# or, engine only:
dotnet add package Talewright --version VERSION
```

Replace `VERSION` with a published version, such as `0.5.0-preview.1`. Preview versions must be
requested explicitly. If nuget.org isn't in your NuGet configuration, add
`https://api.nuget.org/v3/index.json` as a source.

## Writing extensions

For Talemark 2 resource stats, use `IGameStateView.GetExactBaseStat` and `GetExactStat`
instead of the legacy integer projections. `StatDefinition.ExactMin`, `ExactMax` and
`ExactDefault`, character `ExactStats`, item `ExactModifiers`, and
`IStatModifier.GetExactModifier` carry exact values; use the exact `StateChanges` overloads
to emit resource changes. The integer APIs remain appropriate for whole stats.

- [C# story example](../../examples/CSharpStory/README.md): registering a predicate and validating Talemark at build time.
- [Extension points](architecture.md#6-extension-points): what can be replaced and where.
- [Writing your own ruleset](../../engine/src/Talewright.Rulesets.Generic/README.md#writing-your-own-ruleset).
- [Authoring metadata](authoring-analysis.md#c-project-registrations): export the same registrations for editor analysis without automatically loading project code.

## Building a story model directly

When constructing `StoryDefinition` and its scene steps directly instead of compiling Talemark, supply a
deterministic, non-empty `ContentFingerprint` before saving. The compiler builds its fingerprint from its replay
version, the compatibility ID, and source file paths and contents sorted by path; without a compatibility ID it
leaves the fingerprint unset. A direct producer must define its own stable fingerprint policy rather than rely on
the compiler's source-based value or an unspecified model hash.

Choice keys are recorded in save history. Keep each key associated with the same intended choice; compiler-style
declaration-index keys such as `c0` can refer to a different choice after insertion or reordering. Give directly
constructed choices stable keys. Likewise, step IDs must be unique within their scene and stable across live
reloads when author-session continuity is expected.

Loop identity includes pass-specific behavior: step IDs in a loop body are scoped per pass, counted-loop checks use
[per-pass roll keys (#975)](https://github.com/squid-farm/talewright/issues/975), and an
[inventory-loop choice (#876)](https://github.com/squid-farm/talewright/issues/876) replays by its choice key,
replay identity, and the pass's item binding. A producer building loop steps directly must preserve those identities
and bindings when rebuilding the story.

These identities do not make arbitrary story updates compatible. See the [save format and update behavior](save-format.md#compatibility)
and the decisions in [#171](https://github.com/squid-farm/talewright/issues/171) and
[#478](https://github.com/squid-farm/talewright/issues/478).
