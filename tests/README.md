# Testing the engine and player

This is the repository-wide verification guide. Product suites live alongside
their areas in `engine/tests`, `player/tests`, and `tooling/*/tests`; root `tests`
contains Python CI/Nx contracts. Performance workloads and report tools live in
`benchmarks`.

## Bounded transcript and History

`TranscriptHistoryTests` covers the bounded main and History transcript mounts,
non-actionable recorded choices, stable save identity, keyboard focus, shared image
URLs, opt-in acquisition, and paging or closing during image transfer or decode.
Native accessibility coverage is in `NativeTranscriptHistoryTests`.

The main transcript keeps 20 prior passages plus the current one mounted; History pages
use the same bound, so at most 42 passage components coexist. The opt-in
`RealCorpusTranscriptPresentationTests` follows 120 choices, text-only and illustrated,
and checks those mount and image-URL lifecycle bounds:

```bash
python3 player/tests/run_e2e.py web --browser chromium --filter 'FullyQualifiedName~RealCorpusTranscriptPresentationTests'
```

Its choice-to-DOM timings are local observations, not device budgets, and the lifecycle
counts don't measure retained browser memory.

## Generating test stories

`Talewright.TestStories` contains reusable `IfFaker`, `ChoiceFaker`,
`SceneFaker`, `DivertFaker`, `ExpressionFaker`, `EffectFaker`,
`SubstitutionFaker`, `ImageFaker`, markup and skill-check helpers. They
construct deterministic Talemark fragments; the seeded `TaleFaker` composes
them into scenes and prose. `ManifestFaker` builds manifest YAML and returns
references for declared variables, flags, characters, items and factions. It
also supports text variables, triggers, creation configuration and other game
metadata. Its sections follow the order in which each kind of declaration is
first added:

```csharp
var manifest = new ManifestFaker("test-story", "Test story", "start", 42);
var count = manifest.Number("count", 0);
var ready = manifest.Flag("ready");
manifest.Character("player", "Tester");

var tale = string.Join('\n',
    SceneFaker.Header("start"),
    IfFaker.Block(ready, SubstitutionFaker.Variable(count)),
    ChoiceFaker.Create("END", "Leave"));
var source = new StorySource(new Dictionary<string, string>
{
    [StorySource.ManifestFileName] = manifest.Build(),
    ["main.tale"] = tale,
});
```

Fragments such as `IfFaker.Open` and `MarkupFaker.LinkOpen` can also form
deliberately incomplete inputs. Keep literals when the exact syntax, diagnostic
range or malformed YAML is the behavior under test. `RealisticStory` and
`PerformanceCorpus` use these helpers while preserving their reference corpus bytes.
The console benchmark's scene loops and slow-input ladder also use the shared
fakers; fingerprint tests protect their reference inputs byte for byte.

Keep literal source where the exact text is the behavior under test: parser and
compiler tests that assert exact Talemark syntax, malformed source, diagnostics or
ranges; YAML/schema tests of authored YAML syntax; editor and LSP tests that mutate
precise text or assert positions; and split-configuration tests where file boundaries
matter. The checked-in story corpus and byte-sensitive performance fixtures stay
byte-stable. JavaScript schema and VS Code tests keep their own static YAML fixtures
because they can't use the .NET faker library.

## Native accessibility synchronization

Native AT-SPI activation acknowledges a requested action before Blazor and WebKit finish
updating the UI. Before taking a one-shot accessibility snapshot, use `AssertState` or
`Observe` to wait for the expected state. In particular, wait for the passage to become
visible after closing Settings: an open modal excludes the transcript from the
accessibility tree.

Browser document navigation can finish before Blazor renders. `PlayerTest` waits for the
library after initial navigation and reload when the test starts in the library; standalone
tests wait for their own startup state. Wait for the expected UI state rather than sleeping
or retrying an entire test.

## Fast .NET tests

```bash
dotnet test
```

For an explicit Release invocation, use `dotnet test Talewright.slnx -c Release` and verify
the output reports actual test counts.

The root solution includes compiler, runtime, rules, narrative, and core tests. It does **not** discover UI
tests or require downloaded browsers.
[Talewright.E2E.slnx](../player/tests/Talewright.E2E.slnx) is a separate,
opt-in solution under `player/tests`.

### Replay traversal regression gates

```bash
MSBUILDDISABLENODEREUSE=1 dotnet test engine/tests/Talewright.Runtime.Tests -c Release \
  --filter FullyQualifiedName~ReplayAllocationTests
```

`StoryHistoryTests` and `ContinuationSaveTests` count transitions through the shared replay path:
exact restore traverses the full saved timeline, including redo, once even when the visible cursor
is in the middle; stored and inserted automatic transitions are distinguished; continuation-base
restore replays its suffix once; and an incompatible exact replay falls back to the checkpoint.
These assertions make duplicate full or cursor-prefix replay observable independently of final-state
equivalence. In a separate test worktree, deliberately replaying the full four-transition save made
the middle-cursor assertion observe eight transitions; replaying its three-transition cursor prefix
made it observe seven. Neither mutation is part of the implementation.

`ReplayAllocationTests` keeps fixture compilation and history construction outside the measured
operation, warms each synchronous save or restore once, then checks current-thread managed
allocation and the resulting cursor/history. The 10,000-choice historical `PerformanceCorpus` loop
has a 64 MiB ceiling for exact and continuation restores at both end and redo cursors. A smaller
independent loop also covers legacy and continuation-base restore under the same ceiling. Save ceilings are 12 MiB for
the independent loop and 32 MiB for the realistic fixture. The 20-chapter realistic story exercises
automatic transitions and has 896 MiB exact-replay and 768 MiB continuation ceilings; these
allow about 48% and 25% above the current measured work, respectively, while
keeping the deterministic gate below the historical allocations. The test also reports (but does
not gate) one ordinary next-choice allocation and elapsed time at depth 9,999.

These are cumulative managed allocations for one operation, not retained heap, peak memory, or
browser/WebAssembly measurements. The Release-only test intentionally does no measurement in Debug.
For wider scale, cursor, timing and environment comparisons, see the
[performance scorecard](../docs/developer/performance-scorecard.md).

Save coverage includes optional metadata, unsupported-format rejection and canonical replay identity in the runtime
suite, plus modal focus/escape, narrow light/dark layout, summaries, redo-aware discard protection,
failed writes, failed loads and reload/process-restart persistence in the player suite.
Both IndexedDB and native Linux file storage are exercised; save lists never replay histories.
Quick Save tests cover repeated replacement, names colliding with the checkpoint's display label,
story isolation, redo and process/reload persistence, created identity, quota/transaction-abort
and native I/O failures. Sticky-toolbar tests check Quick Save during actual scrolling.
Story-update tests distinguish replay-only rejection from checkpoint-enabled continuation on both
web and desktop, preserving stored bytes and already-applied effects across load and restart.

### Reproducible performance budgets

```bash
DOTNET_TieredCompilation=0 dotnet run --project benchmarks/Talewright.Benchmarks -c Release

# Opt in to the 10,000-element slow-input extension; this may take several minutes.
DOTNET_TieredCompilation=0 dotnet run --project benchmarks/Talewright.Benchmarks -c Release -- --slow-input-stress

# Run just the two choice-recovery ladders, including 10,000, without the other workloads.
DOTNET_TieredCompilation=0 dotnet run --project benchmarks/Talewright.Benchmarks -c Release -- --choice-recovery-stress

# Check the realistic-corpus allocation ceilings without the other workloads.
DOTNET_TieredCompilation=0 dotnet run --project benchmarks/Talewright.Benchmarks -c Release -- --realistic-only

# Measure warm current-text completion and hover across symbol-table sizes.
DOTNET_TieredCompilation=0 dotnet run --project benchmarks/Talewright.Benchmarks -c Release -- --current-text-requests

# Measure cold and warm Find All References on the 20-chapter realistic story.
DOTNET_TieredCompilation=0 dotnet run --project benchmarks/Talewright.Benchmarks -c Release -- --references

python3 player/tests/run_e2e.py web --filter FullyQualifiedName~PerformanceTests
```

The console workload generates 100/1,000/10,000-scene stories with substitutions,
effects and choices. It measures in-memory compilation and authoring analysis,
ZIP load+compile, startup, save serialization, full restore and Back+Forward at
100/1,000/10,000 choices. Restore verifies cursor
and event counts. It also compiles and analyzes a 20-chapter `RealisticStory`.

Each operation warms once, then reports median, nearest-rank p95 (the maximum
of seven samples), and median and maximum current-thread managed allocations.
Results are grouped by workload and marked PASS or FAIL for enforced budgets,
or INFO when no budget applies. A final result summarizes the budget checks and lists any failures.
Compilation and analysis rows also print the source-byte denominator and median
and maximum allocated bytes per source byte. The denominator is the sum of
`Encoding.UTF8.GetByteCount` over every text in `StorySource.Files`: it includes
the manifest and Talemark files, but not paths, image data or an added UTF-8 BOM.
For compilation and analysis, source generation, byte counting and extra
result validation are outside the measured region. Current-thread allocation is
valid because these operations are synchronous on the measured thread; use a
correctly scoped total-allocation measurement if that changes.

Time-budgeted rows fail when p95 exceeds the budget (listed below). Analysis, the
realistic compile row, and slow-input timings are report-only: they add no hard
wall-clock CI gates. The realistic compile and analysis rows instead fail if
**any** measured allocation exceeds their respective byte-per-source-byte
ceilings. First compile includes compiler JIT cost; later sizes share a warmed
process. Timings are not cold OS/process startup measurements, peak memory or
guarantees for arbitrary author code. For comparisons, record the runtime,
corpus, CPU, power source and power mode, and run without other build/test work.

The `--current-text-requests` workload publishes a story-wide snapshot, then
measures framed in-process LSP completion and hover requests after edits to a
separate current buffer. It uses 100, 1,000 and 10,000 cross-file scene symbols,
with 100 scenes per catalog file. Each operation has three warmups and seven
samples; the reported p95 is the maximum. Managed bytes use the process-wide
counter so work on server threads is included; concurrent background analysis
may therefore contribute if a run is heavily delayed. The 20 ms request p95
target is reported, not enforced as a CI timing gate.

The `--references` workload opens a chapter of the 20-chapter `RealisticStory`
and requests references, with declarations, for a scene divert and the
widely used `alarm` flag. Each sample edits the open chapter and waits for the
analysis to publish. It then times a cold request, which builds that analysis's
name index, and a warm repeat. Both get three warmups and seven samples, with
the same process-wide allocation counter. The 20 ms warm p95 target is reported,
not enforced.

The default slow-input ladder analyzes paragraphs with substitutions and inline
conditions, single-line substitutions, nested block conditions, nested
parentheses, unary prefixes, unmatched emphasis, unclosed links, plain choices,
choices with requirements and effects, broken choice lines, and one unclosed
choice label of the requested length at 1, 5, 10, 20, 50, 100, 500 and 1,000
elements. Broken choice lines must report one TW1011 per line, and the unclosed
label must report one TW1011. At 1,000 lines and above, broken choice lines also
fail if any measured analysis allocation exceeds 104 bytes per source byte, which
keeps recovery well below the cost of analyzing the valid choice it approximates.
Sizes past a nesting limit must recover with exactly one
TW1016 and no other error. The opt-in
extension adds 10,000 for each shape. A process-isolated language-server test
compiles and analyzes the 10,000-level nested-condition, parenthesis and
unary-prefix cases, verifying one TW1016 diagnostic and no spurious TW1005.
Their elapsed times are reported for observation only, not used as a shared-CI
threshold.

#### Allocation ceilings and ratchet

The realistic reference is `RealisticStory.Create(new RealisticStoryProfile { Chapters = 20 }).ToSource()`
with the default seed 57057. The harness prints its scene, file and UTF-8 byte counts
on every run so corpus changes are visible.

These rows fail if **any** measured allocation exceeds their ceiling, in bytes per source byte:

| Workload | Ceiling B/source byte |
|---|---:|
| Compile realistic 20 chapters | 44 |
| Analyze realistic 20 chapters | 57 |
| Slow broken choice lines, 1,000 lines and above | 104 |

Completion-query allocation ceilings are measured in bytes per query:

| Workload | Ceiling B/query |
|---|---:|
| CompletionSitesAt | 3,500 |
| StoryCompletion.Complete | 8,050 |

When a change lowers a workload's allocation, lower its ceiling to the new measured
maximum plus 10%, rounding up. Base the measurement on CI's `tests / checks` log: runtime
patch versions shift allocations slightly, and CI has measured above local runs. The ceilings
are meant to catch large regressions such as duplicated passes, not small, justified growth.
Don't raise a ceiling without the project lead's approval.
The ceilings live in `benchmarks/Talewright.Benchmarks/Program.cs`.

Budgets deliberately allow slower CI/author machines: compile 100/1,000 scenes
500 ms and 10,000 scenes 2.5 s; ZIP load+compile 750 ms / 3 s; startup 250 ms;
save 500 ms; restore and Back+Forward 2 s. Browser tests independently enforce
upload+WASM compile+first playable render within 5 s (1,000 scenes) and 15 s
(10,000 scenes), then actually activate the next choice. They include ZIP
generation/transport, not engine compilation alone. They run with the ordinary
three-browser suite against trimmed Release output.

For recorded results, see [Performance](../docs/developer/performance.md).

### Real-file BenchmarkDotNet suite

A separate, out-of-process BenchmarkDotNet suite measures real files. The
seven-sample `Talewright.Benchmarks` runner above remains the fast correctness/budget
check; it is not presented as BenchmarkDotNet evidence.

The deterministic corpus generator counts `story.talewright.yaml` within the file total and
creates exact expanded-byte totals. The four named tiers are 10 / 100 / 500 / 1,000
files, 100 / 1,000 / 10,000 / 50,000 scenes, 0.5 / 5 / 25 / 50 MiB, and
100 / 1,000 / 5,000 / 10,000 / 100,000 choice-history depth. Scene IDs and references are
unique/valid; generated story content includes substitutions, effects, conditions,
tags, priorities and bounded hub selection. Only the generator is stored in git.
It records the seed, counts, byte totals, archive size and a SHA-256 content
checksum. Repeated comment padding makes the primary ZIPs highly compressible;
a separate deterministic low-compressibility case exercises a larger upload.

```bash
# Check every tier's disk/ZIP compile, end-of-history save, and redo save without timing.
dotnet run --project benchmarks/Talewright.BenchmarkDotNet -c Release -- --verify-corpora

# Full core suite, with five warmups and thirty measured iterations per case.
TALEWRIGHT_BENCHMARK_OUTPUT="$PWD/artifacts/performance/metadata" \
  dotnet run --project benchmarks/Talewright.BenchmarkDotNet -c Release -- \
  --filter '*StoryBenchmarks*' --artifacts artifacts/performance/core

# Focused independent file-count, byte-volume, scene-count and history-depth cases.
dotnet run --project benchmarks/Talewright.BenchmarkDotNet -c Release -- \
  --filter '*IndependentDimensionBenchmarks*' --artifacts artifacts/performance/dimensions

# Realistically shaped stories of about 1,000 and 10,000 scenes.
dotnet run --project benchmarks/Talewright.BenchmarkDotNet -c Release -- \
  --filter '*RealisticStoryBenchmarks*' --artifacts artifacts/performance/realistic

# Exact and one-over directory/ZIP file-size, aggregate-byte, file-count and depth checks.
dotnet run --project benchmarks/Talewright.BenchmarkDotNet -c Release -- \
  --filter '*BoundaryInputBenchmarks*' --artifacts artifacts/performance/boundaries

# Generate a corpus outside the BenchmarkDotNet lifecycle, for integration workloads.
dotnet run --project benchmarks/Talewright.BenchmarkDotNet -c Release -- \
  --generate-corpus Gigantic artifacts/performance/gigantic-story

# Full web, single-RID and universal desktop publication (45-minute bound each).
python3 benchmarks/performance/run_publication.py \
  --story artifacts/performance/gigantic-story \
  --cli tooling/cli/src/Talewright.Cli/bin/Release/net11.0/Talewright.Cli.dll \
  --output artifacts/performance/publication

# Run one method or tier by matching its BenchmarkDotNet name/parameter.
dotnet run --project benchmarks/Talewright.BenchmarkDotNet -c Release -- \
  --filter '*LoadAndCompileDirectory*Large*' --artifacts artifacts/performance/large
```

The benchmark harness uses the .NET 11-compatible BenchmarkDotNet 0.16 preview.
Treat results after a runtime or harness upgrade as a separate baseline.
The default job uses one out-of-process launch, five warmups and thirty measured
iterations so the reported p95 has more than a handful of samples. The reports
include BenchmarkDotNet full JSON and CSV, GitHub-flavored Markdown,
P95/mean/dispersion, GC counts and managed allocations. A metadata JSON sidecar
records the commit and dirty-worktree flag, corpus seed/checksum/dimensions,
BenchmarkDotNet and .NET runtime versions, OS, CPU, architecture, physical and
runtime-available memory, and the configured power/cache note. The recorded worker
peak working set is process-wide (including setup/harness), not per-operation or
retained memory. Set `TALEWRIGHT_BENCHMARK_POWER_CACHE` to describe local power/cache
conditions; GitHub-hosted runner cache and power settings are not controlled.

The suite also measures a fresh CLI process validating the corpus, warmed runtime
startup/first frame, directory and ZIP loading, compilation, choices, serialization,
real `FileSaveStore` write/read, restore, Back/Forward and story-only CLI publication.
The warmed hub-choice case separately measures selection from the generated bounded
hub, which offers at most 20 storylets. `BoundaryInputBenchmarks` times exact and
immediately-over former directory ceilings (now accepted) and the ZIP text file-size,
expanded-size and file-count defenses at their former 5 MiB / 50 MiB / 1,000-file values (the
defaults are now far higher), plus directory nesting depth. The runtime suite also checks
save-size and choice-key limits and plays, saves and restores a 100,000-choice playthrough. Existing
compiler/runtime/CLI/player tests provide matching ZIP, UTF-16/BOM, upload, save-store,
past-the-former-choice-cap and failed-publication safety checks. Those hard correctness/limit assertions
remain separate from noisy performance comparisons.

The corpus tiers measure size and limits, not story structure: each scene has one real
destination, the scenes form a single ring with no endings, and one hub matches every scene.
`RealisticStoryBenchmarks` compiles a story generated by `RealisticStory`, shaped like a real story:
- chapters of about 50 scenes, with branches that merge at bottlenecks and paths that sometimes cross;
- one hub per chapter matching 10–15 storylets plus shared act rumors, with storylets looping back;
- skill check retry loops and occasional deaths;
- conditions, effects, items and substitutions;
- a finale with five endings, and one unreachable cut scene every ten chapters.

`RealisticStoryProfile` holds its ranges and weights; `RealisticStory` only decides structure. `TaleFaker`
(in `Talewright.TestStories`) writes each scene with one call: titles, labels, prose with substitutions,
speaker lines, inline conditions and choices, all declared by a generated cast's manifest. Other generated
tests can use it directly, for example `fake.Scene("camp", fake.Choice("END"))`. Bogus (pinned) supplies the
seeded randomness, names and text. Each chapter, act and the finale has its own seed, so changing one part
leaves the other files unchanged, and the same profile and seed produce the same files within a Bogus
major version. Upgrading
Bogus to a new major version may change the generated story, so treat benchmark results from before and
after such an upgrade as separate baselines. `RealisticStoryTests` keeps the generated story's shape
within realistic ranges.

The full browser and native integration workloads are opt-in because they compile
the 50 MiB / 50,000-scene tier. The manual/scheduled `Real-file performance`
workflow runs them separately from ordinary per-PR browser and Linux UI tests:

```bash
python3 player/tests/run_e2e.py web --filter 'FullyQualifiedName~RealCorpusBrowserPerformanceTests'
python3 player/tests/run_e2e.py linux --filter 'FullyQualifiedName~RealCorpusNativePerformanceTests'
```

Browser integration records archive upload through first playable passage, a choice,
IndexedDB write/restore, browser identity and main-thread long tasks. Restore checks
the bounded 21-passage play window and compares the current passage with the
original history, which can include hub offers as well as authored choices.
Back/Forward checks compare the adjacent passages from that same history after the
restore timer stops. The Linux Photino case records fresh application open through
first playable passage and a choice. These are single end-to-end observations, not
percentiles. The scheduled
workflow separately times real CLI web, single-RID desktop and universal desktop
publication. Each publication is individually bounded at 45 minutes and gets a
JSON result row (`succeeded`, `failed`, `timed_out`, or `runner_failed`), captured
stdout/stderr, exit code, output size, elapsed time and `/usr/bin/time` peak RSS
when available. Later workloads still run after an earlier failure or timeout.
The internal `dotnet publish`/SDK work is process-level integration time, not
engine compilation time. No performance budgets are inferred from one
machine or made a noisy per-PR gate; establish and compare target-specific budgets
after collecting stable baselines.

Every workflow run also publishes a Markdown summary in the Actions run and
stores compact, structured measurements in the `performance-results` branch.
Its `index.md` provides the cross-run overview; `reports/` contains a readable
report and `runs/` contains one JSON record per run attempt, including
BenchmarkDotNet means/p95/allocations, browser/Photino observations,
publication timings, corpus/runtime metadata, and workflow job outcomes. Raw
artifacts remain available from each Actions run for 30 days; the compact trend
records persist on the branch.
The index summarizes only the current run shape. Unsupported archived records remain linked as
original JSON, without format-specific interpretation or invented measurements.

Published workload labels preserve the CSV's `TierName`, `CorpusCase`, and
`Boundary` parameters. Player observations also retain the test outcome, so
measurements emitted before a later test failure are not presented as passing
tests. Browser evidence captures the viewport rather than the full document;
long histories can exceed browser screenshot size limits.

Benchmark setup/build/worker failures produce a nonzero runner exit code.
The bounded-hub case times entering the hub, including generated storylet
selection, rather than choosing from an already populated hub frame. Player
choice timings wait for changed passage content, and restore timings wait for
the loaded-slot confirmation and expected transcript depth. Failed real-corpus
tests remain in published reports even when they emit no measurement JSON.
Publication results completed before interruption are retained from individual
workload files when no aggregate summary exists.

The weekly schedule runs on the repository's default branch. To measure a
different branch on demand, open **Actions → Real-file performance
→ Run workflow** and select that branch; the run report records the selected
branch and commit. Keep branch, runtime, and workload comparable when
interpreting changes, since hosted runner hardware and load can vary.

## One test-authoring surface

All player E2E cases and assertions live in **C#/xUnit** in `Talewright.Player.E2E.Tests`.
Shared behavior tests use `IPlayerDriver`: Playwright drives Chromium, Firefox, and WebKit, while a
thin Python AT-SPI adapter drives the actual Linux Photino window. The adapter contains native UI
actions, observations, process cleanup, and evidence capture only: no test discovery, story scenarios,
expected values, assertions, or separate test-report format.

Use the same xUnit assertions, fixture definitions, and `dotnet test --filter` syntax for both hosts.
DOM/CSS/media checks are explicitly marked `Host=Browser`; CLI/host checks are marked `Host=Linux`.
The runner excludes the other host's cases and combines that scope with your filter. Shared cases have
neither host trait and run on both. Native execution initializes neither Playwright nor a web server.
Browser observations read the DOM in one synchronous snapshot so an upload or library transition cannot
remove controls between a presence check and a text read. A driver regression exercises rapid replacements.

Both drivers gate actions and observations on the player's readiness contract: nothing visible may be
`aria-busy="true"`. The browser driver checks the DOM; the native adapter waits for the player's AT-SPI root
and checks the busy state, which WebKitGTK maps from `aria-busy`.
Act through the driver (`Driver.PressAsync` rather than `Page.Keyboard`) and
wait on locators (`WaitForElement`, `Expect`) rather than pinned element handles, which wait forever on a node
Blazor has replaced. `ReadinessGuardTests` counts raw keyboard input, element handles, fixed sleeps and timeout
overrides outside the drivers against an allow-list with a reason for each use, such as an absence check or a
bounded poll.

## CI and deployment checks

The Build workflow calls the reusable Tests workflow once per run. Tests retains
unit, Chromium, Firefox, WebKit, and real Linux Photino jobs on Ubuntu 24.04.
When the Nx selection includes browser verification, one focused preparation job builds the Release
E2E test output and publishes the regular web host. It uploads those products as an immutable
same-run artifact named with the workflow run and attempt. A manifest binds every payload file's
SHA-256 and file mode to the checked-out commit and run identity; a compressed tar archive retains Playwright's
executable driver permissions. Each browser consumer verifies the manifest before test discovery or
execution. Browser consumers share these files, not a server: each test process still starts its own
local web server and isolated browser contexts.

Consumers download the exact artifact ID and validate the attempt reported by the preparation job.
Rerunning only failed jobs can therefore reuse successful preparation from an earlier attempt of
the same run; artifacts from another run or commit remain invalid.

The three browsers each run four disjoint regression shards, and the Linux suite also runs four
shards;
`run_e2e.py --shard INDEX/COUNT` (or `TALEWRIGHT_E2E_SHARD`) deals the sorted test methods round-robin
so every test runs in exactly one shard, and shard 1 also runs the published-artifact smoke tests.
Regular browser shards consume the downloaded E2E assembly and web host without building, restoring
or publishing them. The convenient local command, `python3 player/tests/run_e2e.py web`, still builds
the test project and publishes the host before running. The shard-1 published-game smoke remains a
separate target with its existing publish path; moving that preparation is a follow-up.

Each browser or Linux test job uploads reports even on success and keeps failed-case evidence for
14 days. Both Build (including package verification) and Tests must pass before any publishing job.

Test projects retain their original project references and suite boundaries.
The `packaging/Talewright/Talewright.csproj` packaging shell bundles the seven headless
assemblies without moving their source or merging their projects. The engine package has no Blazor
dependency. CI packs the `Talewright` and `Talewright.Player` libraries and the `Talewright.Cli` and
`Talewright.LanguageServer` tools, then restores
and builds isolated engine-only and Razor consumers using a fresh package cache.
This checks real package references, the Player's transitive engine dependency,
and its CSS/JavaScript assets, not just project-reference builds. CI also packs and installs
the separate `Talewright.Cli` tool, running JSON validation and story/standalone
publication outside the checkout.
The same isolated package check builds the C# authoring example's web and desktop
hosts, then injects invalid Talemark into its temporary copy and requires the build
to fail with the exact file/line and stable compiler code.

To reproduce the package check locally, pick any version string:

```bash
VERSION=0.0.0-local
python3 -m unittest discover -s tests -p 'test_ci.py' -v
dotnet build Talewright.slnx -c Release -p:Version=$VERSION
dotnet pack packaging/Talewright -c Release --no-build -p:Version=$VERSION -o artifacts/packages
dotnet pack player/src/Talewright.Player -c Release --no-build -p:Version=$VERSION -o artifacts/packages
dotnet pack tooling/cli/src/Talewright.Cli -c Release --no-build -p:Version=$VERSION -o artifacts/packages
dotnet pack tooling/language-server/src/Talewright.LanguageServer -c Release --no-build -p:Version=$VERSION -o artifacts/packages
python3 .github/scripts/verify_packages.py artifacts/packages $VERSION --smoke
```

Use a fresh output directory when changing package versions: verification rejects
unexpected/duplicate packages instead of accidentally publishing stale files.
Pack the four projects sequentially: solution-wide packing can evaluate the
CLI's publish graph concurrently with RCL packing and omit static assets.

Pages publishing also checks the real static output at the site root, where
`play.trytalewright.com` serves it. Use `--base-path /` and
`TALEWRIGHT_WEB_BASE_PATH=/` to reproduce CI exactly; the commands below check a
project-subpath deployment after installing Chromium:

```bash
python3 player/tests/run_e2e.py install-browsers --browser chromium
python3 .github/scripts/publish_samples.py --base-path /talewright --output artifacts/pages
BROWSER=chromium TALEWRIGHT_WEB_ROOT="$PWD/artifacts/pages/wwwroot" \
  TALEWRIGHT_WEB_BASE_PATH=/talewright TALEWRIGHT_TEST_RESULTS="$PWD/artifacts/test-results/pages" \
  dotnet test player/tests/Talewright.Player.E2E.Tests -c Release --no-build \
  --filter FullyQualifiedName~Bundled_sample_assets_work_when_served_at_the_selected_base_path
```

The fixture serves only the selected path, rejecting root requests outside it.
The check opens a bundled sample, verifies Player styling, and activates a choice;
resource/console errors fail it. No sample-specific plot text or route is asserted.
Without `TALEWRIGHT_WEB_BASE_PATH`, browser tests run at the root.

## Browser player tests

Requires the .NET 11 SDK and Python 3. No Node/npm project or PowerShell installation is needed.

```bash
# Once, and again when the pinned Microsoft.Playwright package changes.
# --with-deps may require sudo to install browser system libraries.
python3 player/tests/run_e2e.py install-browsers

# Publishes the real web host in Release, serves it on an owned loopback port,
# and runs the same functional cases in Chromium, Firefox, and WebKit.
python3 player/tests/run_e2e.py web

python3 player/tests/run_e2e.py web --browser firefox
python3 player/tests/run_e2e.py web --browser chromium --filter FullyQualifiedName~StoryLoadingTests
```

### Tuning local E2E speed and CPU use

Both suites build once, then run the selected tests. Two options control how much of the machine they use:

- `--jobs N` (or `TALEWRIGHT_E2E_JOBS`) starts up to N `dotnet test` processes at once and deals the
  selected test methods across them round-robin. For `web --browser all`, every browser gets its own set of
  processes, and at most N of them run at once. For `linux`, each process gets its own Xvfb display, D-Bus and
  accessibility session, XDG directories and export folders. The default is 1, which is the serial behavior CI uses.
  With more than one job, reports are named `<browser>-<n>.trx` or `linux-<n>.trx`. Each process's console
  output goes to a matching `.log` file in `artifacts/test-results/`. The runner prints the log tail for any process that fails.
- `--threads N` (or `TALEWRIGHT_E2E_THREADS`) sets how many test classes one process runs at once
  (xUnit `MaxParallelThreads`). The default comes from `xunit.runner.json`, which is 2. Linux processes always run
  their cases serially.

On a constrained machine, start with `--jobs 2 --threads 1`; raise `--jobs` for faster runs, or lower it if the desktop
becomes unresponsive. `--shard` still applies first, and `--jobs` then splits that shard. Timing-budget classes
are serial only within one process, so `--jobs` above 1 can make performance tests noisy. Run those with the default.

```bash
python3 player/tests/run_e2e.py web --browser all --jobs 3 --threads 1
TALEWRIGHT_E2E_JOBS=2 ./nx run Talewright.Player.E2E.Tests:e2e-linux
```

GitHub Actions browser and Linux native UI jobs use a prebuilt versioned GHCR image
(`ghcr.io/squid-farm/talewright-ui-tests:pw1.63.0-r3`) instead of reinstalling browser/native dependencies
every run. Those jobs call `.github/docker/ui-tests/verify.py` before test execution to enforce
Playwright/.NET compatibility with the checked-out repository pins and to require non-root execution.

The helper uses a temporary publish directory and removes it after the run. The .NET suite owns its Kestrel
static server and browser contexts, waits for readiness, and disposes them without touching other servers.
There are no application test switches and no fake web host.

To run directly against an existing published output:

```bash
dotnet publish apps/web -c Release -o artifacts/web
TALEWRIGHT_WEB_ROOT="$PWD/artifacts/web/wwwroot" BROWSER=webkit \
  dotnet test player/tests/Talewright.Player.E2E.Tests --filter 'Host!=Linux'
```

Use the helper for the normal path; direct invocation requires the matching browser binaries to be installed.

Each case records a screenshot, DOM, trace, and browser-error list under
`artifacts/test-results/<browser>/<case-id>/`. The xUnit output associates the case with that directory.
Local runs keep evidence for every case. CI deletes the directories of passing cases after reading the
TRX reports, so uploads contain traces only for failures.

Browser test classes run two at a time (`xunit.runner.json`); each test still gets its own browser
context, while one published-player server and browser process are shared. Timing-budget classes and
native windows use the non-parallel `SerialCollection`, and `run_e2e.py linux` disables collection
parallelism because native windows share one X display, accessibility bus and save directory.
Functional browser contexts emulate the OS reduced-motion preference so rapid scripted clicks do not
race automatic passage scrolling; motion-specific presentation and preference tests explicitly select the motion mode they
exercise. Before clicking, the browser driver's choice helper brings media above the requested choice
in the visible transcript into view and waits for a loaded image with intrinsic dimensions or the
player's visible image-failure status. This triggers viewport-lazy loading and prevents asynchronous
image layout changes from moving the choice during a click; a no-source image's `complete` flag alone
does not establish readiness. Hidden history and media outside that transcript are not awaited.
Unsettled media times out before the click. Deterministic browser regressions gate image responses and
cover offscreen lazy loading, explicit failure, hidden history, and media that never settles.
The helper then waits for a different current-passage element after each click, not just completion of
the mouse action, so consecutive identical labels cannot race a render.
No retries or longer timeouts are used.
The helper also writes one TRX report per browser. Open traces with the matching Playwright trace viewer
locally; they can contain story text and should not be uploaded to public trace-viewing services.

Console errors, uncaught JavaScript exceptions, failed requests, HTTP error responses, and the Blazor error
banner fail a test. Expected bad-story errors must appear in the player UI, not in an ignored console log.
Evidence capture restores the harness's normal action timeout, independently of shortened deadlines
used by negative tests. Automatic passage reveal temporarily disables browser scroll anchoring in
the transcript so image layout cannot compete with its alignment; reader input restores anchoring.

### Standalone publisher artifacts

`ToolbarTests` measures real passage movement while scrolling down and up, then
checks that the primary controls remain in the browser/native window at narrow
and wide widths. Browser coverage also checks focused-choice/passage clearance,
light/dark backgrounds, history boundaries, disclosure keyboard behavior, modal
Restart confirmation, cancellation, and focus restoration. Restart and Library
are reached through **More actions**; Restart requires confirmation.
Toolbar regressions also delay the JavaScript module response to check initialization
gating, exercise save refresh after tabbing out of the disclosure, and verify the
open popup stays inside a viewport narrow enough to wrap the primary controls.

CI also publishes a selected story with no development samples and tests the
extracted ZIP. Standalone cases are explicitly skipped in normal development-host
runs; opt in with `TALEWRIGHT_STANDALONE=1` and `Artifact=Standalone`.
These checks verify auto-start, title, play, save/load across a host restart,
history, Restart, absence of Library/upload controls during creation and play,
and (in browsers) real styling, JS and network errors.

```bash
dotnet run --project tooling/cli/src/Talewright.Cli -c Release -- \
  publish samples/LostRelic -a --target web --output artifacts/game-web.zip
unzip artifacts/game-web.zip -d artifacts/game-web
TALEWRIGHT_STANDALONE=1 TALEWRIGHT_WEB_ROOT="$PWD/artifacts/game-web" \
  TALEWRIGHT_STANDALONE_CREATION=1 TALEWRIGHT_PUBLISHED_CHARACTER=Mara \
  TALEWRIGHT_WEB_BASE_PATH=/games/published BROWSER=chromium \
  dotnet test player/tests/Talewright.Player.E2E.Tests -c Release --filter Artifact=Standalone

dotnet run --project tooling/cli/src/Talewright.Cli -c Release -- \
  publish samples/LostRelic -a --target desktop --output artifacts/game-desktop.zip
unzip artifacts/game-desktop.zip -d artifacts/game-desktop
TALEWRIGHT_STANDALONE=1 TALEWRIGHT_DESKTOP_EXECUTABLE="$PWD/artifacts/game-desktop/The Lost Relic.sh" \
  TALEWRIGHT_STANDALONE_CREATION=1 TALEWRIGHT_PUBLISHED_CHARACTER=Mara \
  python3 player/tests/run_e2e.py linux --filter Artifact=Standalone
```

The second command publishes all six OS/CPU builds; the native test launches the
universal ZIP's actual launcher and selected self-contained Linux binary.
`--runtime linux-x64` instead creates a flat single-runtime archive; point
`TALEWRIGHT_DESKTOP_EXECUTABLE` at its `Talewright.Host.Desktop` binary.
`TALEWRIGHT_PUBLISHED_TITLE` overrides the expected title for another story.
The Lost Relic case also requires a decoded camp image with its effective alt
(native geometry/browser natural dimensions), and uses Tomas from supporting configuration.
Repeat browser runs with `BROWSER=firefox` and `BROWSER=webkit`. Do not use the web
runner for extracted artifacts: it republishes the development host instead.

Additional illustrated-artifact cases use the same opt-in harness:

- `SceneImageRevealTests` routes a published web host's story requests to a test story and holds
  actual image HTTP responses independently. It covers scene-start alignment and reader control
  at narrow and wide viewport sizes without disabling image warming. Run it with
  `--filter FullyQualifiedName~SceneImageRevealTests` in each browser; it is browser-only.
- Publish a folder matching [ImageStoryFiles](../player/tests/Talewright.Player.E2E.Tests/ImageStoryFiles.cs),
  with its split configuration and JPEG/PNG/WebP files. Set `TALEWRIGHT_PUBLISHED_TITLE="Folder images"`
  and filter `FullyQualifiedName~PublishedImageTests`. The case checks source-fragment text,
  actual decoding across narrative surfaces, keyboard choice/history, and browser Blob sharing
  and narrow layout. It runs on browser and native hosts.
  For external-layout artifacts, also set `TALEWRIGHT_PUBLISHED_EXTERNAL_STORY=1`;
  the browser case inspects resource timing, requires versioned image requests
  under the page's `story/images/` path, and rejects fetching the catalogued `unvisited.png`.
- For `FullyQualifiedName~PublishedImageFailureTests`, publish a story titled `Broken images`
  whose first passage contains `Before`, an undecodable PNG with alt `Broken map`, and a valid
  large JPEG with alt `Working camp`. A `Continue` choice must lead to a passage containing
  `Next passage.`. The test requires visible accessible failure, successful decoding of the
  other image and continued narrative play. Invalid image *references* and unsafe files are
  rejected before host build by the CLI publication tests.
- Publish a two-passage text-only story with a choice in each passage and run
  `StandaloneArtifactTests`, setting its title and leaving creation disabled. This retains the
  play/save/reload/Back/Restart contract without requiring artwork.

Publish each fixture afresh for web and `--runtime linux-x64`, extract each ZIP and point
the harness at that output, not at a source folder or previously published development host.
The illustrated-format and failure tests are explicitly skipped unless their matching title
is supplied; a skipped case is not acceptance evidence.

For a story with opt-in character creation, set `TALEWRIGHT_STANDALONE_CREATION=1`;
the same extracted-artifact test must complete creation before initial play and
after process/browser restart. Its initial passage must contain
`TALEWRIGHT_PUBLISHED_CHARACTER` (default `Tester`), proving identity substitution
survives trimming. All normal title, choices, save/restore, Back and library
assertions remain enabled.

Playwright WebKit is not macOS WKWebView, and Windows, macOS and ARM64 native execution
isn't automated. Before distributing a target platform, extract the ZIP on that machine,
run its launcher and check title and play, saving, process restart and load, Back/Forward
and the library. Windows needs WebView2, Linux WebKitGTK; macOS uses its system webview.
A build-only payload check can't replace this.

## Real Linux desktop tests

This suite launches **Photino itself** and drives the installed WebKitGTK accessibility tree, not a browser
substitute. The same C#/xUnit project uses the distro's Python AT-SPI bindings as a command adapter;
dogtail and Selenium are not needed.

The current target is the Linux development machine: Ubuntu 24.04, distro WebKitGTK 4.1, .NET 11,
system Python 3, GTK 3, Xvfb, and AT-SPI. Windows is tested manually; cross-platform native automation
is not a prerequisite.
The distro's security-updated WebKitGTK is intentionally not frozen at a vulnerable package patch version;
the runner prints the installed versions for diagnosis.

```bash
sudo apt-get update
sudo apt-get install -y libwebkit2gtk-4.1-0 libnotify4 libgtk-3-0t64 \
  xvfb xauth dbus-x11 at-spi2-core libatk-adaptor python3-pyatspi python3-gi gir1.2-gtk-3.0 xfwm4 wmctrl

# Run as your ordinary user, not root.
python3 player/tests/run_e2e.py linux --probe
python3 player/tests/run_e2e.py linux
python3 player/tests/run_e2e.py linux --filter FullyQualifiedName~PlayerBehaviorTests
python3 player/tests/run_e2e.py linux --filter 'FullyQualifiedName~Explicit_story_scenario'
```

The runner builds the production desktop host and the same C# test project, and starts
a private Xvfb/D-Bus/accessibility session and Xfwm4 window manager, with isolated XDG
configuration/cache/data/runtime directories.
GSettings use the isolated keyfile backend with the GTK file chooser pinned to `startup-mode='cwd'`.
Distributions differ here (Linux Mint overrides it to `cwd`; Ubuntu keeps the upstream `recent` default),
and in Recent mode GTK ignores a typed location when Open is activated.
It uses `/usr/bin/python3` so a Python virtualenv does not hide the distro's GI/AT-SPI bindings.
Each case generates its own ZIP bytes or CLI directory directly from the C# fixtures, starts a fresh
Photino process through a JSON-lines adapter, and removes its temporary story files on disposal.
Tests locate controls by accessible roles/names and activate actions or actual keyboard events; no OCR or
coordinate-based clicking is used. Button activation waits for the AT-SPI enabled and sensitive states,
not just presence in the accessibility tree. Archive selection invokes the GTK location entry's own accessible
activation action (rather than sending Enter to the globally focused window) and waits
for the chooser to close; accepting an AT-SPI action alone does not mean GTK opened the selected file.
Native cases run serially within each test process (see `--jobs` above). App logs, accessibility-tree dumps,
screenshots, and adapter logs are retained under `artifacts/test-results/linux/<case-id>/`.
Both hosts produce xUnit results in TRX: `artifacts/test-results/linux.trx` for the native run (`linux-<n>.trx` with `--jobs` above 1).
The xUnit output associates each result with its evidence directory.

The feasibility probe checks bundled-story opening, choice activation, latest-passage focus, character-sheet
exposure, and the real native file chooser. Missing prerequisites, inaccessible controls, or unmatched
native test filters fail explicitly. Neither the native runner nor the browser suite silently skips a
missing engine. The WebKit sandbox is not disabled.
CI runs this probe before the full native suite so a broken chooser fails once instead of timing out
separately in every upload-dependent scenario.

Save-export tests use the test-only `TALEWRIGHT_TEST_ONLY_SAVE_EXPORT_DIRECTORY` override: they
exercise the export action, suggested filename and saved bytes but bypass the native save dialog.
For a real-dialog check on each desktop platform:

1. Save a game, open **Saves**, and export it. Confirm the native dialog suggests a filename
   containing the story title and save name. Cancel and confirm no export was created.
2. Export again, choose a directory and filename, and confirm the resulting file contains the
   original save bytes. Repeat with an existing destination and verify that the dialog requests
   confirmation before replacing it.

## Stable, programmatically supplied stories

`Talewright.TestStories` contains named C# raw-string YAML and `.tale` definitions, rather than checked-in
loose archives/story directories. The compiler accepts a dictionary of logical filenames
and contents:

```csharp
var source = new StorySource(new Dictionary<string, string>
{
    ["story.talewright.yaml"] = yaml,
    ["chapters/main.tale"] = tale,
});
var result = StoryCompiler.Compile(source);
```

Shared helpers produce that dictionary, in-memory ZIP bytes, or a temporary folder. Browser tests upload
the ZIP through the normal file input; native tests open the same bytes/folders using CLI arguments or the
native chooser; runtime tests compile the source directly. Product assemblies never reference this project.

`PlayerScenario` describes a short sequence of user choices with **explicit**, independently written expected
passage text, choices, sheet content, and terminal state. One C# test executes those steps against either
driver. Host-specific cases and all expectations stay in that same xUnit project rather than extending
this into a general testing DSL or introducing Python tests.

To inspect generated files deliberately:

```bash
dotnet run --project engine/tests/Talewright.TestStories -- /tmp/my-talewright-test-stories
```

That command leaves the requested directory for inspection; the normal E2E helpers create and clean their
own temporary files directly. Do not commit generated files. For deterministic checks, prefer `randomness: off`
and deliberate DCs. A dedicated seeded fixture tests replay; no test retries until a preferred roll occurs.

## Coverage and boundaries

| Behavior | Component/runtime/compiler | Three browser engines | Actual Linux Photino |
| --- | --- | --- | --- |
| Explicit branching, gates, hubs/once/priority, nested conditional arms | Yes | Shared scenarios | Same shared scenarios |
| Choice/entry checks, player/NPC, success/failure, effects | Yes | Shared scenarios | Same shared scenarios |
| Items, modifiers, quantities, faction triggers, progression | Yes | Shared scenarios and exact sheet assertions | Shared visible-state assertions |
| No declared sheet / empty declared inventory | Component rendering | Landmark absence and transcript bounds at 960px and 520px | AT-SPI landmark absence and transcript bounds at 960px and 520px |
| Transcript history, restart/replay, library/resume/replacement | Engine state only | Yes | Yes |
| Strong/emphasis/code/line breaks, speech, non-ASCII, inert HTML | Compiler/renderer | DOM assertions | Rendered text scenarios; not DOM-style assertions |
| Multi-file/root/wrapped ZIPs and errors/recovery | Yes | Yes | Generated fixtures and native chooser/CLI |
| Upload above the former 20 MiB cap | N/A | Plays | Invalid uploads |
| ZIP file-count / per-file / total text limits | Exact boundaries and rejection through a limits seam | Not reachable from a browser fixture | Not reachable from a native fixture |
| Folder above former count/file/total ceilings | CLI validates and publishes | Not a browser folder source | Compiles and plays |
| ZIP image above former combined 50 MiB budget | Declared-size reads, repeat reads, cancellation | Real 51 MiB JPEG decodes and plays | Real 51 MiB JPEG decodes and plays |
| Keyboard, latest-frame focus, long-transcript scroll | N/A | Yes | Yes |
| Responsive layout | N/A | Narrow and breakpoint-adjacent viewports | Actual native window resize |
| Light/dark palette and reduced-motion preference | N/A | Browser media emulation | Not automatically asserted; OS-specific preference integration remains a native manual check |
| CLI auto-start, multiple paths, missing/bad paths, Unicode/spaces | Source loading only | N/A | Yes |
| Shipped sample integration | Compilation only | Bundled open/first frame only | Bundled open/first frame only; probe interactions use fixtures |

The sample smoke guards the real authored files and embedded-resource packaging. Detailed assertions do
not depend on its plot, wording, branch count, or route to an ending; deterministic fixtures cover the details.

The suite does not claim every possible story-path permutation, exact visual pixel equivalence, screen-reader
speech correctness. Only library
states reachable in the production hosts are included: there is no test host to fabricate empty/loading/failing
library implementations.

## Other desktop platforms

- **Windows / WebView2 (manual):** Playwright supports attachment through CDP. A Windows fixture could launch
  Photino with `WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS=--remote-debugging-port=<owned-port>` and an isolated
  `WEBVIEW2_USER_DATA_FOLDER`, then use `Chromium.ConnectOverCDPAsync`. Verify Photino startup/readiness,
  profile isolation, native chooser coverage, and process cleanup on Windows before claiming this coverage.
  Never enable remote debugging in the normal application.
- **Linux / WebKitWebDriver:** viable only after integrating WebKitGTK's automation-enabled context and
  session/view-creation hooks in the native host. Installing the driver alone does not automate stock Photino.
  This uses the WebDriver protocol with a client such as Selenium, not Playwright's WebKit protocol.
  Playwright has no supported direct attachment to the embedded WebKitGTK view; that is not a limitation
  on automating the Linux app itself. The current AT-SPI suite already does that with distro accessibility
  dependencies and needs no native fork or remote-debugging endpoint.
- **macOS / WKWebView:** Playwright cannot directly attach to an arbitrary WKWebView. Investigate native
  accessibility/XCTest automation on a macOS runner. SafariDriver drives Safari, not the Photino window.
- **Playwright WebKit is not Safari or the installed system webview.** It provides valuable engine coverage
  but cannot replace these native integration checks.

References: [Playwright .NET runners](https://playwright.dev/dotnet/docs/test-runners),
[WebView2/CDP](https://playwright.dev/docs/webview2),
[WebKit versions](https://playwright.dev/docs/browsers#webkit),
[WebKitGTK automation context](https://webkitgtk.org/reference/webkit2gtk/stable/method.WebContext.set_automation_allowed.html),
[automation-controlled views](https://webkitgtk.org/reference/webkit2gtk/stable/property.WebView.is-controlled-by-automation.html).

## Author Debugger checks

`dotnet test tooling/cli/tests/Talewright.Cli.Tests -c Release` covers CLI argument handling,
scene search over 1,000 scenes, all prerequisite types, character creation,
validation and failed-reload preservation. Reload tests also cover explicit YAML
gating, invalidated setup IDs, stale generations, concurrent play/compile,
atomic-save/rename/delete/burst patterns, watcher retry and shutdown.
Runtime author-reload tests verify pre-entry visits/effects/RNG/trigger parity,
changed current-entry behavior, schema/choice-meaning rejection and failed
candidate cascades without touching the good run.
Scenario tests cover character/setup/choice/edit/jump replay, cursor and redo, exact identities,
explicit cross-source adoption, normal-save forks, typed values and byte/field/command limits.
File/model checks verify one-shot overwrite confirmation, atomic replacement, rejected imports,
source-map retention, protected export paths (including parent symlinks), and unchanged input saves.

`python3 player/tests/run_e2e.py linux --filter FullyQualifiedName~DebuggerTests`
builds and exercises the actual native workbench: repair/reload, late-scene
search, setup, seed, choices, recorded explanations, watched Talemark adoption,
YAML restart gating, incompatible-history preservation and graceful window close.
The portable-scenario case performs setup at scene1000, explains a branch, reloads Talemark, edits state,
rolls dice, exports with pending redo, closes the native process and imports in another process.
Re-exported bytes must match before Forward resumes the retained redo.
It uses the same isolated
Xvfb/D-Bus/AT-SPI infrastructure as the player; assertions remain in C#.
Set `TALEWRIGHT_DEBUGGER_EXECUTABLE` to an installed tool's
`Talewright.Debugger.dll` to check packaged assets outside the checkout.
Package verification checks debugger/native assets, headless launch errors and
exclusion from Player packages and published games.
For a copyable fixture and beginner-oriented manual release checks, use the
[debugger test plan](../docs/guide/debugger-test-plan.md).
