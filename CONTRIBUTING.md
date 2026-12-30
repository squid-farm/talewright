# Contributing to Talewright

Thanks for helping. This page gets you building and testing. For how the code fits together, start with
the [architecture tour](docs/developer/architecture.md).

Report vulnerabilities privately using the [security policy](SECURITY.md).

**Before adding settings or syntax:** read the
[naming conventions](docs/developer/naming-conventions.md). This applies to human
contributors and coding agents; author-facing YAML keys use lowercase kebab-case,
not the casing of their C# implementation.

## Dependency updates

Dependabot reports security alerts but does not open update PRs. Submit dependency
updates as focused PRs that keep the existing pins and update anything tied to
the dependency, such as shipped license notices or the prebuilt UI test image.
Keep the usual CI checks enabled.

## Compatibility freeze

Talewright's compatibility promise starts with **1.0.0-preview.1**, which has not shipped yet. Until
then the story format can still change.

From that release on, compatibility guarantees apply within a major Talewright version:

- Don't make backward-incompatible changes to Talemark syntax or meaning, the manifest schema, the
  save format, replay evidence, choice identities or gameplay behaviour.
- Additive changes are fine if they do not change existing stories or saves: no character or word
  that existing prose may already use becomes reserved, existing stories compile the same way, and
  the [golden save tests](engine/tests/Talewright.Runtime.Tests/SaveSamples/golden/README.md)
  pass unchanged.
- A breaking change within the major version is allowed only for a severe defect, such as a security
  or data-loss bug. It needs a project-lead decision, advance notice, an explicit version bump and
  migration guidance. A detectable incompatible old form must fail with an actionable message that
  names its replacement.
- A deliberate major-version break does not require a severe defect, but it must be part of a
  deliberate major release with a project-lead decision, advance notice and migration guidance.
  Detectable incompatible inputs must fail with an actionable message.

These guarantees cover the author-facing story format, saves and replay evidence. Author Debugger
scenario files, tooling, C# extension APIs and NuGet APIs remain outside this format guarantee,
although failed loads must preserve the active session and original stored bytes.

## Set up

You need the [.NET 11 SDK](https://dotnet.microsoft.com/download/dotnet/11.0). On Linux the desktop
host and Author Debugger also need WebKitGTK 4.1 (`sudo apt install libwebkit2gtk-4.1-0`).
SDK 11 is needed to build, and apps that embed the headless engine must target .NET 10 or later; see
[supported .NET versions](docs/developer/csharp-extensions.md#supported-net-versions).

```bash
dotnet build
dotnet test                                                       # fast .NET suite, no browsers

dotnet run --project apps/desktop -- samples/LostRelic   # desktop player
dotnet run --project apps/web                            # web player dev server
dotnet run --project tooling/cli/src/Talewright.Cli -- validate samples/LostRelic   # CLI
```

To install the current checkout's CLI, debugger and VSIX locally without a release,
run `python3 tooling/install-dev.py` (Linux/macOS). Add `--global-tool` to replace
your global CLI while keeping its executable path. See the
[local development installer](docs/developer/cli-setup.md#install-the-current-checkout-for-local-testing)
for prerequisites, editor profiles and selecting the development CLI.

The normal test command runs on .NET 11. Apps targeting
.NET 8 or .NET 9 must use an older Talewright package version or upgrade to .NET 10 or later.

BL0016 remains a warning in the player, debugger, and player tests so JS interop exception handling
can be reviewed. Suppress it at an individual call only after confirming how its exceptions are handled;
don't add a catch solely to silence the warning.

## Player UI tests (opt-in)

```bash
python3 player/tests/run_e2e.py install-browsers
python3 player/tests/run_e2e.py web       # Chromium, Firefox, WebKit against the Release-published web host
python3 player/tests/run_e2e.py linux     # real Photino window through AT-SPI
```

Tests use small stories defined in C#, not the samples. See [tests/README.md](tests/README.md) for
prerequisites, targeted runs, performance budgets and other platforms.

PR checks run affected projects. To run every regular CI check on a branch without deploying, use
the [full branch verification workflow](docs/developer/nx-ci.md#run-the-full-pipeline-on-a-branch-without-deploying).

## Repository layout

| Path | What |
|---|---|
| `engine/src/Talewright.Core` | State, events, ruleset contracts, deterministic randomness |
| `engine/src/Talewright.Graphs` | Directed graphs and reachability for story analysis |
| `engine/src/Talewright.Rules` | Conditions, effects, checks, triggers, storylets |
| `engine/src/Talewright.Narrative` | Templates, grammar, presentation-independent documents |
| `engine/src/Talewright.Rulesets.Generic` | Opt-in d20 RPG ruleset (`ruleset: rpg`) |
| `engine/src/Talewright.Talemark` | Talemark and `story.talewright.yaml` compiler and diagnostics |
| `engine/src/Talewright.Runtime` | Story sessions, history, saves, author sessions |
| `packaging/Talewright` | Packaging shell: ships the seven engine projects above as one NuGet package |
| `player/src/Talewright.Player` | Shared Blazor UI (Razor Class Library) |
| `apps/desktop` / `apps/web` | Photino desktop host / Blazor WebAssembly host |
| `tooling/authoring/` | Editor-neutral workspace and project metadata infrastructure |
| `tooling/cli/` / `tooling/debugger/` | `talewright` tool and the native Author Debugger |
| `tooling/vscode-talewright/` | VS Code extension, syntax, snippets, and manifest schema |
| `engine/tests/`, `player/tests/`, `tooling/*/tests/` | Tests colocated with the area they exercise; shared story fixtures live in `engine/tests/Talewright.TestStories` |
| `benchmarks/` | Engine budgets, BenchmarkDotNet workloads, and publication measurements |
| `tests/` | Repository-wide CI and Nx contract tests; not product test suites |
| `samples/` | Example stories (never referenced by engine code) |
| `examples/CSharpStory` | Package-based C# extension example |

The root solution groups projects by the same responsibilities. Project names,
namespaces, assembly identities, and published package IDs are independent of
these source paths. Directory placement communicates ownership; project references
and package checks enforce what actually ships. Engine code does not depend on
tooling. Shared build settings and Nx orchestration remain at the repository root.

## Picking up work

[GitHub Issues](https://github.com/squid-farm/talewright/issues) is the backlog and the
[project board](https://github.com/orgs/squid-farm/projects/1) tracks status and priority.

1. Check the issue's blockers, parent, assignees and linked PRs.
2. Claim it: assign yourself and comment with your branch/worktree.
3. Work on a branch, ideally in its own `git worktree`.
4. Open a PR with `Closes #N` (or `Refs #N` for partial work) and test evidence.

To keep reviews focused and respect CI resources, please follow these baseline requirements before opening a pull request:

* **Build and test locally:** Your environment must be set up to compile the project and run the test suite. Do not use GitHub Actions CI as your compiler or test runner.
* **Verify AI-assisted code:** You are welcome to use AI tools to help write code or documentation, provided you review, compile, and test the output yourself. Unverified, uncompiled, or "drive-by" AI-generated PRs will be closed immediately without review.
* **Claiming issues:** Only comment to claim an issue if you have a working local build environment and are ready to actively work on it. Stale or unverified claims may be removed so others can pick up the task.

Contributors, agents and multi-worker sessions: follow the full [issue workflow](docs/developer/issues.md),
including its [project decision-making policy](docs/developer/issues.md#project-decision-making).

## Docs

Author-facing docs (`README.md`, `docs/guide`, `docs/reference`) are written for non-programmers:
task first, short paragraphs, examples before rules. Put implementation detail in `docs/developer` or
the project READMEs. When behavior changes, update the [Talemark syntax reference](docs/reference/talemark-syntax.md)
and [error codes](docs/reference/diagnostics.md) in the same PR.

## Language changes

Coding agents should start with the repository's [agent guidance](AGENTS.md).
Before proposing or implementing Talemark syntax, read the
[operator registry](docs/reference/talemark-operators.md) and complete the
[language-change checklist](docs/developer/language-changes.md). The checklist covers alternatives,
diagnostics, and the parser, schema, editor and documentation changes that must ship together.
