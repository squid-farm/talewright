# CLI reference

The `talewright` command creates, validates, lints, runs, debugs and publishes stories. It is an
optional tool for authors who want to make a standalone web or desktop game; you do not need it to
share a story zip with friends. See
[Get the story-checking tools](../guide/cli-installation.md) to install a standalone download or the
.NET tool.

| Command | Does |
|---|---|
| `talewright new [folder] [--id <id>] [--title <title>]` | Creates a runnable starter story folder. |
| `talewright validate <story>` | Checks a story folder for errors and warnings. |
| `talewright lint <story>` | Checks compiler diagnostics and configurable Talemark-aware rules. |
| `talewright run [story]` | Validates and plays a story folder in a native window. |
| `talewright debug <story>` | Opens the Author Debugger. |
| `talewright publish <story>` | Builds a story zip, web game or desktop game. |

Run `talewright` without arguments to see the root help; it exits successfully. Use
`talewright --help` or `talewright <command> --help` to list commands and options. Invalid commands,
missing arguments and unknown options show Spectre CLI's human-readable error and fail with exit 2.
`validate` and `lint` keep invocation errors machine-readable when `--format json` is selected.
Run `talewright --version` (or `talewright -v`) by itself to print the CLI's build-stamped
informational version and exit successfully. Both the standalone CLI and the .NET tool report this
value, including any `+...` source-revision metadata.

For the usual one-file web game, start with the [sharing guide](../guide/sharing-your-story.md#a-web-game).
The less common desktop split-build and file-replacement details are covered below.

## new

```bash
talewright new my-story
talewright new stories/night-ferry --id night-ferry --title "The Night Ferry"
talewright new
```

Creates `story.talewright.yaml` and `story.tale` with a valid two-scene starter story, one choice and an
ending. The folder is created if needed. If omitted, `folder` means the current directory.

By default, the story ID and title come from the folder name: `night-ferry` becomes ID `night-ferry`
and title `Night Ferry`. Use `--id` and `--title` to choose them explicitly. IDs must use lowercase
kebab-case; if no valid ID can be derived from the folder name, the command asks you to provide `--id`.

The command never overwrites. It refuses a folder containing `story.talewright.yaml`, any `.tale`
file, or either file it would create. Other files, such as a README or `.git`, are left alone.
After creation it prints the file paths and next steps:

```text
In a terminal opened in the story folder, run:
  talewright run .
Open the story folder in VS Code.
```

The run command uses the current directory instead of quoting the folder path. POSIX shells,
PowerShell and Command Prompt use different path-quoting rules, so open a terminal in the story
folder before running it.

## Options shared by all commands

Put `--non-interactive` after the command name:

```bash
talewright validate path/to/story --non-interactive --format json
talewright publish path/to/story --output story.zip --non-interactive --force
```

`--non-interactive` guarantees that the CLI never asks a question, even if a script runner provides a
terminal. It does **not** imply `--force`, skip validation, or change diagnostics, logging or JSON.
There is no `--ci` alias. `validate`, `run` and `debug` do not ask CLI questions today; they accept the
option for the same contract. `run` and `debug` still open their graphical windows; this option does
not change confirmation dialogs inside those windows.

## validate

```bash
talewright validate path/to/story
talewright validate path/to/story --format json --warnings-as-errors
```

Runs the same compiler as the players on a folder containing `story.talewright.yaml` and `.tale` files. Validation
proves the story is well formed; it doesn't play every possible path.

| Option | Effect |
|---|---|
| `--warnings-as-errors` | Fail if there are compiler warnings. Warnings pass by default. |
| `--format json` | Machine-readable output (below). |

### Output contract

| Exit code | Meaning |
|---|---|
| 0 | Story accepted (or help shown). |
| 1 | Compiler errors, or warnings when `--warnings-as-errors` is set. |
| 2 | Invalid command, or the input couldn't be read. |

Human output prints `file:line:column: severity CODE: message` per diagnostic, then a final status.
Operational errors go to stderr.

An advisory hosting-size warning also goes to stderr when the source-only estimate
exceeds recorded itch.io guidance. It does not change the exit code, compiler diagnostics,
JSON schema, or `--warnings-as-errors` policy. Generated runtime and precompressed files
are excluded from this estimate; `publish -a --target web` measures the final extracted
payload instead. See [artwork and hosting size](../guide/sharing-your-story.md#artwork-and-hosting-size).

`--format json` writes exactly one JSON object to stdout, with no progress or help text:

```json
{"schemaVersion":1,"success":true,"diagnostics":[]}
```

- Each diagnostic has `code`, `severity` (`error` or `warning`), `message`, `file` (relative to the story),
  `line` and `column`. Positions are one-based; `0` means unspecified. `--warnings-as-errors` doesn't
  change reported severities. Diagnostics with source ranges also include exclusive `endLine` and
  `endColumn` positions.
- Operational failures (exit 2) return `success: false`, empty `diagnostics` and
  `error: {"code": "TWCLI001" | "TWCLI002" | "TWCLI003", "message": "..."}`: `TWCLI001` for invocation errors,
  `TWCLI002` for input errors, and `TWCLI003` for invalid lint configuration.
- A readable folder with no `story.talewright.yaml` is a compiler diagnostic (`TW4002`), not an operational error.

## lint

```bash
talewright lint path/to/story
talewright lint path/to/story --format json --warnings-as-errors
talewright lint path/to/story --rule TWL001=error
```

`lint` includes compiler diagnostics once, then applies shared Talemark-aware rules. Compiler diagnostics
cannot be suppressed by lint configuration. Lint findings use stable `TWL` codes and source ranges;
their JSON diagnostics include exclusive `endLine` and `endColumn` positions.

The optional `talewright.lint.json` file lives at the story root, beside the canonical manifest:

```json
{
  "rules": {
    "TWL001": "warning",
    "TWL002": "warning"
  },
  "suppressions": {
    "chapters/draft.tale": ["TWL001"]
  }
}
```

Rule severities are `off`, `warning` or `error`. Naming style is your choice, so both naming rules are
`off` until you enable them; config values override those defaults. A suppression hides only the listed
lint rule in that relative file. Paths use forward slashes and cannot contain `.` or `..` path segments.
Repeat `--rule ID=SEVERITY` to override configuration for individual rules; command-line values take
precedence. `--warnings-as-errors` uses the same policy as `validate`, and warnings otherwise pass by
default.

| Option | Effect |
|---|---|
| `--rule <ID=SEVERITY>` | Override one rule's severity (`off`, `warning`, or `error`); may be repeated. |
| `--warnings-as-errors` | Fail if any compiler or lint warning is reported. |
| `--format json` | Machine-readable diagnostics, including ranges for lint findings. |

Invalid configuration, including unknown rule IDs or malformed suppression paths, is an explicit
operational error (`TWCLI003`, exit 2).

## run

```bash
talewright run path/to/story
talewright run
```

Plays a story folder from its configured start in the normal player. Omit the folder to use the current
directory. The command validates first, reporting diagnostics as `validate` does; compiler errors
exit 1 without opening a window. A ZIP or publishing step is not needed.

The window opens only that story, with normal player saves and no Library navigation or debugger
panels. It uses the same per-user save location as the desktop player. The command stays open until
the window closes; Ctrl+C or stopping the task closes the window. Cancellation exits 130.

**Requirements.** A graphical desktop and the OS webview: WebKitGTK 4.1 on Linux
(`libwebkit2gtk-4.1-0`), WebView2 on Windows, WKWebView on macOS. There's no browser fallback.
Linux x64 is runtime-tested; Windows, macOS and other architectures are built but not runtime-verified.
Missing folders, assets or prerequisites, and native launch failures, exit 2 with `TWCLI002`.

## debug

```bash
talewright debug path/to/story
talewright debug path/to/story --scene temple.altar
```

Opens the native Author Debugger and waits for it to close. For a walkthrough, see
[Testing your story](../guide/testing-your-story.md#3-jump-to-any-scene-with-the-author-debugger).
`--scene <id>` preselects a scene in setup; it does not start the scene automatically. If the story
compiles but the ID does not exist, the command exits 2 with `TWCLI001` before opening the debugger.
If the story has compiler errors, the debugger still opens with those diagnostics and the requested
scene is selected if it exists after the errors are fixed.

**Requirements.** A graphical desktop and the OS webview: WebKitGTK 4.1 on Linux
(`libwebkit2gtk-4.1-0`), WebView2 on Windows, WKWebView on macOS. There's no browser fallback. Linux x64
is runtime-tested; other platforms need validation. Missing folders, assets or prerequisites, and native
launch failures, exit 2 with `TWCLI002`. Compiler errors appear in the window so you can fix and save
without closing it.

**Workbench behavior.** See the testing guide for [scene setup and inspection](../guide/testing-your-story.md#3-jump-to-any-scene-with-the-author-debugger),
[live edits, jumps and navigation](../guide/testing-your-story.md#change-state-without-starting-over),
and [source reload/restart](../guide/testing-your-story.md#editing-while-you-test).
For API and reconstruction invariants, see the [runtime documentation](../../engine/src/Talewright.Runtime/README.md#live-editing-and-author-navigation).

**Distribution.** Debugger assets ship in the CLI tool, not in Player packages or published games.
See the testing guide for [portable scenarios and read-only player-save forks](../guide/testing-your-story.md#share-and-restore-a-debugging-scenario)
and a [hands-on test plan](../guide/debugger-test-plan.md). Author scenarios never become player saves.

## publish

```bash
talewright publish path/to/story --output story.zip
talewright publish path/to/story -a --target web --output game-web.zip
talewright publish path/to/story -a --target desktop --output game-desktop.zip
talewright publish path/to/story -a --target desktop --runtime win-x64 --output game-windows.zip
talewright publish path/to/story -a --target desktop --split --output desktop-builds/
talewright publish path/to/story -a --target all --output builds/
```

Validates first, then builds. For a walkthrough, see [Sharing your story](../guide/sharing-your-story.md).

| Option | Effect |
|---|---|
| `-o`, `--output <path>` | Output ZIP, or output directory with `--split` or `--target all`. |
| `-a`, `--all-in-one` | Include the player and engine, opening only this story (no samples). Without it, the zip holds `story.talewright.yaml`, `.tale` files and safe, supported files from `images/` in their folder layout. `--a` is not accepted. |
| `--target web` | Default. A static site with a root `index.html` and relative URLs. |
| `--target desktop` | A self-contained desktop app. |
| `--target all` | With `-a`, publish both targets after one validation, as `web/<story-id>-web.zip` and `desktop/<story-id>-desktop.zip` under the output directory. Cannot be combined with `--runtime`. |
| `--runtime <rid>` | Desktop only: a single platform instead of all six. `linux-x64`, `linux-arm64`, `win-x64`, `win-arm64`, `osx-x64` or `osx-arm64`. |
| `--split` | With `-a --target desktop`, write one self-contained ZIP per supported runtime into the `--output` directory. With `--target all`, put those ZIPs in its `desktop/` directory instead of the universal desktop ZIP; the web ZIP is unchanged. Cannot be combined with `--runtime`; it is not supported for story-only or web output. Filenames are `<story-id>-<rid>.zip`. |
| `--force` | Authorize replacement without asking, independently of `--non-interactive`. |

### Advanced: split desktop output

```bash
talewright publish path/to/story -a --target desktop --split --output desktop-builds/
```

This builds each of the six supported RIDs once and writes six ZIPs, such as
`desktop-builds/my-story-linux-x64.zip` and `desktop-builds/my-story-osx-arm64.zip`.
Each contains one story-named folder with a launcher (`.sh`, `.command` or `.cmd`, depending on
the platform), plus that runtime's apphost and supporting files under `internal/`. The published
story, engine license and deployment instructions remain inside the package. PDB inclusion is unchanged.
The universal `start.*` launchers are not included. These are unsigned
standalone ZIPs, not installers or macOS app bundles.

If any output already exists, an interactive terminal lists the existing paths and asks once
whether to replace the set. Declining preserves every existing file and exits 2. In non-interactive
or redirected use, an existing output requires `--force`; `--force` authorizes replacing the full
set. The output directory is created as needed. Build and archive all six outputs to temporary files
before replacing any destination, so a build/archive failure leaves the previous set intact.

The six final file replacements are not one filesystem transaction. A machine crash or filesystem
failure during that final replacement phase can expose a partial set; ordinary replacement errors
trigger best-effort rollback, retaining recovery backups if rollback itself fails. Concurrent
publishers targeting the same directory are not locked out. Do not rely on cross-file atomicity or
crash durability. Each ZIP independently retains the published-output limits.

For `--target all`, an existing `web/` or `desktop/` is listed for confirmation (or requires
`--force` when non-interactive). The whole target directory is replaced, including any other files
inside it. Both targets are staged before replacement; ordinary replacement errors trigger
best-effort rollback. Concurrent publishers are not locked out, and replacement of both targets is
not an atomic or crash-durable transaction.

### Advanced: replacing an existing archive

For a new output path, publication never asks a question. For an existing file, an interactive
terminal shows the full destination path and asks `Replace it? [y/N]` **before** compiling or building.
Type `y` or `yes` to replace it. No, Enter, end-of-input or any other answer cancels publication,
leaves the existing file alone, and exits 2. The question is written to stderr, not stdout.

With `--non-interactive`, redirected stdin, stdout **or** stderr, there is no question and no
confirmation input is read. An existing destination fails with guidance to choose another `--output`
path or add `--force`. Piping `yes` into publish is not approval.

For an intentional scripted update:

```bash
talewright publish path/to/story --output story.zip --non-interactive --force
```

`--force` also works on its own in an interactive terminal without asking. It never bypasses story
validation or build errors.

**Advanced safety detail: overlapping publications.** Without force, a file that appears while publishing is not overwritten.
For an approved existing file, publish compares its content fingerprint, size, timestamps and link
target again just before replacement. If it has observably changed or disappeared, publish fails
instead of using the earlier approval. Retry to approve the current file, choose a new path, or
explicitly use `--force`. Force permits replacement even if the destination appears or changes.

The completed ZIP is staged beside the destination and moved into place; the original is not deleted
first. The check and replacement are separate operations, **not** a filesystem transaction or a
lock against other programs. A change in that final gap, or a replacement indistinguishable by the
checked content and metadata, may not be detected. Do not run concurrent publishers against the same
path when that distinction matters. No universal atomicity or crash-durability guarantee is made
across operating systems and filesystems.

**Web output** runs on any static HTTP(S) host, including beneath a subpath, and can be uploaded to
itch.io as an HTML5 game. Players need no backend or .NET.

**Desktop output** is one universal zip with self-contained .NET for Windows, Linux and macOS on x64 and
ARM64. Extract everything; the ZIP creates a story-named folder. Run its story-named `.cmd` (Windows),
`.sh` (Linux) or `.command`
(macOS) launcher; the universal launchers pick the right platform. Runtime support files
remain under `internal/`; the launchers resolve their files from their own location, so the launcher's working
directory does not need to be the package root. A single-runtime or split zip is smaller and uses only
the matching story-named `.cmd`, `.sh` or `.command` launcher. Photino supplies the
native binaries, so any platform can be built from any machine. Linux x64 is runtime-verified; Windows,
macOS and ARM64 builds are unverified. Players need the OS webview (WebKitGTK 4.1, WebView2 or
WKWebView). Output isn't an installer, signed, notarized or a macOS `.app` bundle.

**Author requirements.** A .NET 11 SDK and package restore access. Installed tools carry their
templates, binaries, UI assets and the engine license, so no source checkout is needed. The generated
host uses precompiled Player binaries and copies their JS modules as static assets.

All export formats preserve supported image files so the exported story passes the
same compiler lookup as the source. Web hosts keep an external `story/` directory.
Desktop hosts pack manifest and story text into one versioned, compressed `story.storypack`;
images stay external under `story/images/`. Universal desktop bundles share that one pack
and image directory across runtimes.
Web hosts fetch individual images when needed. Deploy the complete extracted web
archive, including its `story/` directory.

**Failures.** Compiler or build errors exit 1. Invalid invocation, input, output or missing tools exit 2.
A failed build leaves any existing output unchanged and never writes a partial zip. `publish` prints
human-readable diagnostics only (`--format json` is for `validate`).

**Limits.**

| Input | Limit |
|---|---|
| Story folders | No authored file-count or byte ceiling; folder depth 64 |
| Symbolic links inside the story | Rejected |
| Published output | No Talewright file-count or byte ceiling |

Staging preserves the root manifest, supporting `.talewright.yaml` fragments, `.tale` files and
supported images. Other files are not bundled automatically. Large publications still need
enough disk space and time to build and write. A disk or write failure is reported without
replacing an existing good output with a partial archive.

Hosting-size warnings are advisory and do not prevent publication. Check your chosen host's
limits before uploading. ZIPs opened by the player keep separate damaged-archive protections
(100,000 source files, 256 MiB per file and 1 GiB total expanded text, and a 1 GiB browser upload)
that sit far above real stories. Browser memory, not these limits, is the practical ceiling for very
large stories; use an all-in-one publication to distribute a standalone game.
