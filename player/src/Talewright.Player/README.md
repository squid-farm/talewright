# Talewright.Player — the shared Blazor UI

A Razor Class Library containing the whole user interface. Both hosts render a single component,
`<TalewrightApp />`, so desktop and web are identical. In source it depends on
`Talewright.Runtime`; as a NuGet package it depends on `Talewright`, so installing `Talewright.Player`
brings in the engine too. It uses the Runtime API and the read-only `IGameStateView`, not engine internals.

This is a Razor UI library for building your own host with C# extensions, not an executable app.
Story authors don't need it. See [C# extensions and packages](../../../docs/developer/csharp-extensions.md).

## Components (`Components/`)

| Component | Job |
|---|---|
| `ReaderPresentation` | Initializes `PlayerPreferencesStore`, then renders its child content with a `PlayerDiagnostics` cascade. Hosts can use it around reader surfaces so preferences and diagnostics are shared consistently. An optional `Diagnostics` parameter preserves a host-owned report instance. |
| `ReaderSettingsDialog` | Standalone player Settings dialog. `OpenAsync(returnFocus)` opens it and restores focus to the supplied element when it closes. |
| `TalewrightApp` | Root. Uses `ReaderPresentation` for preference initialization and the diagnostics cascade. Library screen listing `IStoryLibrary` stories plus a `.zip` upload (`InputFile`, buffered to memory because browser streams can't seek). Compiles the chosen story; offers an explicit autosave resume choice before character creation or play; shows `DiagnosticList` on errors, otherwise `StoryPlayer`. Shares one bounded image warmer across keyed player replacements. Parameters: `AutoStartStoryId`, `LibraryEnabled` (true by default), `MaxUploadBytes` (1 GiB). |
| `StoryLibraryView` | Reusable library markup. `Entries` is null while loading; `OnOpen`, `OnUpload`, `OnResumeStory` and `OnOpenDiagnostics` report user actions to the host. `CurrentStoryTitle`, `Error`, `FailedTitle` and `Diagnostics` provide presentation state. It does not open, compile or own stories. |
| `LibraryStartupStatus` | Reusable library-disabled startup status. `State` selects loading or failure; `Title`, `Error`, `Diagnostics` and `CanRetry` supply state, while `OnRetry` and `OnOpenDiagnostics` return actions to the host. |
| `AutosaveResumePrompt` | Reusable autosave checking/resume/error prompt. `State` is `AutosaveResumeState.Checking`, `Available` or `Unavailable`; optional `Summary`, `Error` and `CanRetryCheck` supply details. `OnResume`, `OnStartNewGame` and `OnRetryCheck` return actions to the host. It never reads or writes saves. |
| `StoryPlayer` | Composes the play screen around Runtime's `StoryPlaythrough`, including its save operations and pending/error state, while keeping prompts, dialogs, file picking and transcript focus in the host UI. Passes state and callbacks to focused children rather than mixing their markup with session orchestration. Shows a character sheet only when the story declares stats, items or factions that the author's `game.character-sheet` setting doesn't hide, and gives the transcript the full layout column when no sheet is needed. Parameters: `Story`, `Seed`, `Character`, `OnExit`, `Visible`, optional `SaveStore` and `SaveExporter`; direct consumers can pass a validated `ResumeHistory`. |
| `DiagnosticReport` | Root-level modal with an inspectable session report and optional download control; opened from the library, failed-startup screen, or More actions during play. |
| `PlayerToolbar` | Sticky themed title/navigation/save header, More actions disclosure for Settings/Diagnostics/Restart/Library, and modal Settings/Restart dialogs. Enabled states and actions come from the parent; Library and Diagnostics are omitted when their callbacks are not supplied. |
| `SavedGamesPanel` | Accessible modal Saves dialog, summary list, named-save input, import/export, explicit overwrite and conditional load confirmation; persistence and replay state live in the parent. |
| `StoryPassage` | One history frame's title, document and chosen-label echo. |
| `StoryChoices` | Numbered menu, with unavailable choices disabled and visibly marked; end/replay controls and visible history-limit notice. |
| `DocumentView` | `RenderedDocument` → `<p>` paragraphs, speech (`.tw-speaker` + line) and notes (`.tw-note-check/-change/-info`). |
| `InlineView` | Styled runs → `<strong>`/`<em>`/`<code>` (nested for combined styles), `<br>`, and `MediaView` for resolved images on every narrative surface. |
| `MediaView` | Claims an already-warmed image lease when available; cold images retain viewport-lazy acquisition and all images decode/present independently. Responsive image, effective alt and accessible visible failures; releases its lease when unmounted. |
| `CharacterSheet` | Built from story declarations: stats grouped by `StatCategory` (skills at 0 hidden), effective value with the modifier shown when items change it, inventory with counts (including “Nothing.” when declared items are not held), and player faction standings with tier names. `Visibility` (from `StoryDefinition.CharacterSheet`) removes sections the author hid; `HasSections` tells hosts whether any section remains. A dating-sim ruleset gets a dating-sim sheet automatically. |
| `DiagnosticList` | Errors first, then warnings, each with `file:line:col`, code and message. |

Unavailable choices are native disabled buttons. Assistive technology receives their rendered
text and “Unavailable” status; Tab skips them, and number keys do not activate choices.
After navigation, independently arriving images can bring the start of the current passage closer
to the toolbar when the page grows. Reader scrolling or interaction ends this realignment, without
moving focus or delaying choices; the first passage retains the title-bar-at-top behavior.

## Browser API (`window.Talewright`)

While a story is mounted, the player exposes a read-only, deeply frozen API with
`apiVersion === 1` and `capabilities: { invoke: false, fragments: false, pluginData: false }`.
The synchronous getters return snapshots of the latest committed player state; they do not
expose mutable engine objects or a Blazor interop reference.

```js
const api = window.Talewright;
if (api?.apiVersion === 1) {
    const meta = api.getMeta();
    const frame = api.getFrame();
    const unsubscribe = api.subscribe(({ type, meta, frame }) => {
        console.log(type, meta.currentScene, frame);
    });
    // Call unsubscribe() when the consumer no longer needs updates.
}
```

The read surface returns these snapshot shapes:

| Getter | Snapshot |
|---|---|
| `getMeta()` | `{ storyId, storyVersion, currentScene, isEnded, revision }` |
| `getCharacters()` / `getCharacter(id)` | `{ id, firstName, lastName, pronouns, stats }`; each stat has `{ base, effective }`. Unknown character ids return `null`. |
| `getInventory(characterId)` | Held item groups in engine order: `{ itemId, count, displayName, properties, declaredProperties, definitionOverrides, metadata }`. Metadata includes `stowable`, `divisible`, and `uncountable`; an unknown character id throws `RangeError`. |
| `getState()` | `{ flags, vars, textVars, itemVars, factions, sceneVisits }`; factions include standing and the current tier, and item variables are structured item references or `null`. |
| `getFrame()` | `{ scene, title, blocks, choices, menu, isEnded, continuesPrevious, clearsPrevious }`, or `null` when the mounted story has no frame. Menu entries retain their availability. |

Every `ExactNumber` is represented as `{ exact, number }`, preserving its rational string
alongside its JavaScript number projection. Item properties carry a `type` and typed `value`.
Getters expose current snapshots only; the API provides no state mutation, story execution,
save, filesystem, or network methods.

Frame blocks and inlines use discriminated `kind` values matching the engine's `RenderedDocument`:
paragraphs, blank lines, speech, and notes contain text, line breaks, blank-line inlines, or media.
Text style flags are explicit booleans, and media preserves its id, alt text, accessibility, and
style.

`subscribe(listener)` returns an unsubscribe function and immediately receives the most recently
committed `{ type, meta, frame }` event when the story is already mounted. It then receives each
subsequent committed start, choice/frame, back, forward, load, restart, or ending transition.
An autosave prompt does not publish a snapshot before the player chooses: resuming publishes
`load`, and starting over publishes `start`.
A listener exception is logged and does not prevent other listeners or player transitions.
Replacing or unmounting a story tears down its API; a replacement story receives its own
current snapshot.

The API is player-independent: frames are structured data, not markup, and the API defines
no DOM structure or `.tw-*` classes, so consumers choose how to display them. Media is
described by id, alt text, accessibility and style; the API does not expose a story image URL
or a media-loading capability. Helpers tied to this player's markup are tracked separately in
[#988](https://github.com/squid-farm/talewright/issues/988).

## Story scripts (`Library/StoryScriptOwner.cs`, `wwwroot/StoryScriptHost.js`)

A host opts in to running a story's declared `scripts:` by registering
`StoryScriptCapability.Enabled`; without it the player never creates script URLs and
`TalewrightApp` shows a notice instead. The desktop host and published web host register it;
the generic web host does not.

`StoryPlayer` mounts scripts after it installs `window.Talewright` for the current story, and
unmounts them before it tears the API down, when the library is shown, or when the story is
replaced. Each module is served through `StoryAssets`, imported in declaration order,
and called as `mount(api, { mountPoint, signal })`. On unmount the host aborts `signal`, awaits each
returned handle's `dispose()` in reverse order, removes its mount point and drops its `subscribe`
listeners. Import, missing-`mount`, mount, dispose and listener failures are logged and recorded in
`PlayerDiagnostics` as "Run story script" without affecting other scripts or the story.

Story scripts are separate from Blazor `*.lib.module.js` initializers, which belong to Razor
class libraries and run for every story. Published web games use versioned HTTP module URLs
that support relative imports. Desktop and Debugger hosts use Blob URLs, so relative imports
between story scripts do not resolve there.

## Player preferences

The shared player exposes per-device theme, text-size, reading-width (narrow / normal / wide),
line-spacing (compact / normal / relaxed), reduced-motion (system / reduce) and mechanical-note
visibility settings in the toolbar's More actions menu. `PlayerPreferencesStore` owns the
versioned preferences record and persists it in browser storage, shared across stories. Hidden
mechanical notes are removed from both the display and accessibility tree without changing story
events. Hosts register the store as a scoped service; use `ReaderPresentation` around reader surfaces to
initialize it before rendering and cascade diagnostics. Web hosts should load
`PlayerPreferencesBootstrap.js` before the player stylesheet to apply saved preferences before
first paint; `ReaderPresentation` initializes the store for both web and desktop reader surfaces.
Keep the bootstrap script alongside `PlayerPreferences.js`: the live module imports it for the
shared reading-layout rule. The bootstrap's marked JSON block defines the v1 width and spacing
values, defaults and CSS hooks; the player assembly embeds it for the store and Settings dialog.
Before startup, the bootstrap reads only the record the store writes: invalid JSON or a known
field with the wrong type uses the default layout. Hand-edited records the store never writes,
such as quoted or decimal numbers or duplicate or differently cased keys, can show a different
layout until the store initializes.

Settings dropdowns open an in-page accessible listbox so option text and row padding scale with
the text-size preference, including on desktop hosts whose operating-system popup menus do
not follow page fonts. Enter selects an option, Escape cancels, and Tab selects and moves on.
An open option list stays anchored to its control when the settings dialog scrolls or resizes.

Reduced motion follows the operating system by default. The Reduce setting overrides the system
preference; stories cannot set or override it.

## Story libraries (`Library/StoryLibraries.cs`)

`IStoryLibrary` has `ListAsync()` → `StoryEntry(Id, Title, Origin)` and `LoadAsync(id)` → `StorySource`.
`OpenAsync(id)` additionally returns a disposable `LoadedStory` with optional `StoryAssets`.
Its default implementation wraps `LoadAsync` without image support, so text-only custom
libraries keep working. The compiler's source and pure renderer never own image I/O or resources.

| Implementation | Used by | Notes |
|---|---|---|
| `EmbeddedStoryLibrary(assembly, prefix = "stories/", enableImages = false)` | both hosts | Reads manifest resources named `stories/<Story>/<path>`; a story needs a `story.talewright.yaml`. Built-in sample hosts opt into lazy image resource streams with `enableImages: true`. No HTTP, works in WASM. |
| `FileSystemStoryLibrary(paths)` | desktop | Each path is a story folder, `.zip`, or `.storypack`. Unreadable entries are listed with the error rather than hidden. |
| `CompositeStoryLibrary(params libraries)` | desktop | Concatenates lists; ids become `"<index>|<inner id>"`. |

Register one as a singleton `IStoryLibrary` in the host.
Register `PlayerPreferencesStore` as a scoped service in hosts that render `TalewrightApp` or
`ReaderPresentation`.

### Composing the library and resume surfaces

These components render state supplied by their parent and report actions through typed callbacks.
They can be placed in an author-owned layout without using `TalewrightApp`'s private state or copying
the built-in markup. Supply each component's required action callbacks so its visible controls are
connected to the host:

```razor
<main class="my-player-layout">
    <StoryLibraryView Entries="entries"
                      CurrentStoryTitle="@activeStory?.Title"
                      Error="@libraryError"
                      FailedTitle="@failedStoryTitle"
                      Diagnostics="diagnostics"
                      OnOpen="OpenStoryAsync"
                      OnUpload="UploadAsync"
                      OnResumeStory="ReturnToStoryAsync"
                      OnOpenDiagnostics="OpenDiagnosticsAsync" />

    <AutosaveResumePrompt State="resumeState"
                          Summary="resumeSummary"
                          Error="@resumeError"
                          CanRetryCheck="canRetryAutosaveCheck"
                          OnResume="ResumeAutosaveAsync"
                          OnStartNewGame="StartNewGameAsync"
                          OnRetryCheck="RetryAutosaveCheckAsync" />
</main>
```

`entries` is an `IReadOnlyList<StoryEntry>?`; null shows the loading state and an empty list shows
the empty state. `OnUpload` receives `InputFileChangeEventArgs`, and diagnostics callbacks receive the
button's `ElementReference` so the host can restore focus after closing its report. `resumeState` is
an `AutosaveResumeState`; provide the optional save summary when the host has one. A custom host owns
all callbacks and state transitions, including story loading/compilation, autosave validation and
preservation, and playthrough lifetime. `LibraryStartupStatus` similarly renders disabled-library
loading/failure state when a custom host needs that surface. These components are reusable
presentation, not a session API or a full custom-player framework.

### Player diagnostics

Register a scoped `PlayerDiagnostics` to share the session's report with preferences, and register
`IDiagnosticReportExporter` as `BrowserDiagnosticReportExporter` on web or as a
`LocalDiagnosticReportExporter` with a native path chooser on desktop. `NativeSaveFileDialog.ChooseReportAsync`
provides a text-file chooser for desktop hosts. Without these registrations, hosts still render:
the root keeps a local report and explicitly indicates that download is unavailable. Direct
`StoryPlayer` or media consumers can cascade a `PlayerDiagnostics` instance to capture their failures.
The report keeps the latest 100 warnings and errors and excludes exception messages, paths, story text
and save contents. See [collecting diagnostics](../../../docs/guide/troubleshooting.md#collecting-diagnostics).

### Image host coverage and ownership

| Source/host | Image display |
|---|---|
| Native desktop, command-line story folder | Supported: live safe local files |
| Native Author Debugger, story folder | Supported: accepted-source image generations |
| Built-in desktop/web samples | Supported: opt-in lazy embedded resource streams |
| Desktop ZIP / browser upload | Retained compressed archive with lazy, bounded image reads |
| Generated published desktop host | Supported: packed manifest/story text in `story.storypack`; safe external images in the adjacent `story/` directory |
| Generated published web host | Supported: external `story/` directory; viewport-lazy HTTP, including static web subpaths |
| Custom library using only `LoadAsync` | Text works; images show unavailable unless it supplies a capability |

Generated hosts reuse the publisher's validated staging and shared image presentation. They
do not embed story text or images in program files. Desktop uses `FileSystemStoryLibrary` over
`story.storypack`, with images, stylesheets and scripts from the adjacent `story/` directory
(one directory shared above the universal runtime folders). The pack contains a versioned,
GZip-compressed MessagePack payload. Version 5 adds script paths; versions 3 and 4 remain readable.
Text is represented as arrays of UTF-8 string chunks so individual files and the aggregate payload
are not limited to one MessagePack string or in-memory buffer.
The standalone web overlay registers `PublishedStoryLibrary` with a page-base-relative
`story/` HTTP client. Its `index.json` lists staged paths and individual SHA-256 versions,
so static hosts need no directory listing. Discovery is refreshed per page load; text is
loaded before compilation, while image HTTP streams open only when an occurrence acquires
its existing viewport-lazy lease. The player imports each declared script directly from its
versioned HTTP URL. Each indexed content URL carries its own hash: a text-only update
leaves image URLs unchanged, and changed images have new URLs. Failed text/index requests
surface as story-open errors; failed image requests preserve narrative and effective alt.
Host-owned HTTP clients outlive individual loaded stories. Development hosts embed the samples
instead. See the author guide's
[artwork and hosting size](../../../docs/guide/sharing-your-story.md#artwork-and-hosting-size)
for the advisory source estimate and final web-payload measurement.
Static hosts must serve the story's `.tale` and `.yaml` files as well as JSON, supported
images and any declared JavaScript modules. ASP.NET Core's extension allowlist needs
explicit `text/plain` mappings for story text, as used by the extracted-artifact test host.
Published Windows, macOS and ARM image playback remain unverified; Linux x64 and three browser
engines have extracted-artifact coverage.

`TalewrightApp` cascades the accepted `StoryAssets`. Direct `StoryPlayer`/`DocumentView`
consumers can supply a `CascadingValue<StoryAssets>` with `StoryAssets.FromDirectory` or
`FromResources`, and must await `DisposeAsync` when replacing the accepted story or closing the host.
Successful replacement cancels the old capability and unmounts its media; failed adoption
preserves the previous capability/playthrough. Opening the library merely hides the mounted
story, retaining its history URLs. A capability's identity is a source generation: refresh it
even when presentation text is unchanged so retained components cannot show stale assets.

The catalogue/resolver policy is reused without reading image bytes. Folder open rechecks
catalogue membership and rejects symbolic links in the path. Files remain live: later reads
may see changed bytes or fail. Each mounted occurrence acquires a lease only near the viewport.
Within one accepted owner generation, identical resolved paths share one read/transfer and
Blob URL. Alt, style and decode remain per occurrence. Removing one holder cannot cancel a
transfer needed by another. Final release retires the entry and revokes its URL exactly once;
a later acquisition reads the live file again. Late retired completions cannot affect a new entry.
There is no all-story read or global durable cache. Streams are disposed after transfer;
observers, cancellation and receivers belong to occurrences. Owner teardown invalidates
entries and awaits asynchronous browser URL cleanup. Sharing removes duplicate transfers/data;
it does not bound distinct images retained by history or guarantee one decoded bitmap.
There is no eviction, unique-image budget or history virtualization. Images are never exposed as
filesystem browser URLs or fetched from remote addresses.

The app's `StoryImageWarmer` discovers media in the current scene's direct incoming/outgoing
connections and hub offers, excluding the current scene. It walks compiled content, including
choice and hub-offer shown text and both conditional branches, without evaluating conditions or
changing story state. A round-robin scheduler starts at most one transfer per connected scene at a
time, without a separate global cap. It selects later images only as each scene's transfer finishes.
Back/Forward waits 500 ms before starting the replacement plan. Transfers already in flight remain
tracked across navigation and source replacement; within a generation, arriving media can claim an
existing lease. Warming never delays navigation or bypasses viewport-lazy presentation. Failed
speculative transfers can be retried at viewport entry even when a media occurrence already claimed
the failed lease. Completed
neighboring images remain retained while the current plan needs them.

ZIP opens use `ArchiveStoryImages.Open`, which takes ownership of the compressed input even
when loading fails. A loaded story retains one parsed archive, not expanded image copies.
Source discovery uses the shared configuration/narrative predicates and root mapping.
Compressed input (including the separate 1 GiB browser upload guard), expanded
content, each expanded read, and retained stream/Blob ownership are distinct concerns.
ZIP images have no combined expanded text/image budget. Image reads are chunked; the .NET ZIP
reader handles entry lengths and validates checksums when the expected length is reached. A failed
image transfer does not prevent other images from loading. Text archives retain their separate
100,000-source-file, 256 MiB per-file and 1 GiB total actual-read defenses, including
configuration text and BOM bytes. These archive-text defenses are not folder authoring limits.
Folders have no authored source-count or byte ceilings; path/link/depth checks remain. None of
these protections certifies a story or bounds retained history memory. Late read/decode failures preserve the adopted narrative
and show the effective alt with an accessible error. Rejected candidates, accepted replacement
and teardown release archive/input resources after image transfers drain.

`LibraryEnabled=false` requires an `AutoStartStoryId` and removes Library navigation
and upload UI during both creation and play. A failed startup shows diagnostics
and lets the player retry the selected story. Auto-start alone does not disable
the library. Published web and desktop hosts explicitly disable it.
Pass `TalewrightApp.Options` for custom `CompilerOptions`; its default preserves
built-in behavior. Use one explicit options factory for the player and build-time
validation, as in the [C# example](../../../examples/CSharpStory/README.md).
`TalewrightApp.OnTitleChanged` reports the loaded/resumed story title or null on library return.
The web host uses `PageTitle`; the desktop host updates its native window title.

## Saves and history

Register `ISaveStore` for the host: `FileSaveStore` on desktop or the scoped
`IndexedDbSaveStore` from `Talewright.Player.Saves` on web. `TalewrightApp` supplies it to `StoryPlayer`;
custom consumers without a store still play normally but have no save controls.
Register `ISaveFileExporter` to enable export: `BrowserSaveFileExporter` on web or
`LocalSaveFileExporter` with a native save-file chooser on desktop. Hosts without an exporter still
support importing and normal saves. Import validates the existing save format and full replay against
the current story before writing a named slot; a name collision requires explicit confirmation.
Import does not load the save or replace the separate Quick Save checkpoint. Export reads the stored
bytes unchanged; canceled dialogs do not write a file.
`NativeSaveFileDialog` dispatches the chooser to the host's UI thread and prefills the suggested
name. Linux uses GTK 3; Windows and macOS hosts must include `AlvorKit.NFDe.Native` 1.3.0.2,
which provides [Native File Dialog Extended](https://github.com/btzy/nativefiledialog-extended)
under the zlib license.
`StoryPlaythrough` owns named/quick save writes, restore-before-replace loading, automatic and
trigger-save ordering, failed-autosave preservation, retry state and stale-operation protection.
The host still chooses the store, decides whether to resume an available autosave, and presents the
resume and load-confirmation prompts, save list, import/export controls and storage-specific file
pickers. `StoryPlayer` formats the shared operation state as player-facing messages and handles focus
and scrolling after UI actions.
**Autosave** is enabled by default for stories played with a registered `ISaveStore`. The player
writes one separate recovery slot at the initial playable point and after each completed choice.
It offers **Resume saved game** or **Start a new game** when the story is opened again; it never
restores silently. Resuming or loading a save does not itself write an autosave. Failed writes leave
the last committed recovery save intact, do not stop play, and show **Retry autosave** with storage
advice. Autosave is separate from named saves and Quick Save. The Saves list shows it as a
read-only **Autosave** entry that can be loaded or exported but not overwritten; because the next
choice replaces it, it does not count as safely saved progress for the load confirmation.
The desktop file store and web IndexedDB store both support it. A custom host must implement the
autosave methods on `ISaveStore`; without a store, play continues without persistence.
**Quick Save** writes/replaces one dedicated checkpoint for the story, without named-save
overwrite confirmation. It uses the same atomic storage, summary and persisted-progress
load guard as named saves. The dialog marks it **Quick Save checkpoint**, independently of
user-entered names; Quick Save can never overwrite a named slot. Failure keeps the previous
checkpoint and reports advice; retry using Quick Save.
Before replacing a Quick Save or trigger checkpoint, the player checks that the existing checkpoint
restores with the current story. An incompatible or damaged checkpoint is kept and reported.
Use **Saves** to open the modal and automatically refresh its list. New entries show scene title,
actual UTC save time and character name. Missing/malformed details are explicitly unavailable;
listing never replays a story. Saving to an existing name requires **Confirm overwrite**.
Loading asks **Load save** / **Keep playing** only when the complete current replay state
(including seed, character, cursor and redo) is not persisted in any slot. The store is checked
again before loading; a failed write never counts as a saved state.
Escape or **Close saves** returns focus to the toolbar. Storage errors offer **Retry save list**.
Load failures preserve the current playthrough and show an alert. Operations
disable conflicting controls while in flight. Browser saves live only in that origin's IndexedDB:
clearing browser/site data removes them; no server account or cloud sync exists.

Back/Forward restores state, choices and transcript together. Choosing after Back discards redo.
Playthroughs have no choice limit.
Authors can disable these controls with `undo: false`. Restart starts a fresh playthrough but does not
delete manual saves or autosave.
See the [runtime compatibility policy](../../../engine/src/Talewright.Runtime/README.md#history-and-saves).

## Styling (`wwwroot/talewright.css`)

Hosts link `_content/Talewright.Player/talewright.css`. The
[styling guide](../../../docs/guide/theming-your-story.md#custom-properties-and-stable-classes) lists the supported custom
properties and stable classes. The player tests pin those hooks independently of the guide so that removing
a hook from both the guide and the player still flags a breaking change for existing themes.
Host and story stylesheets can override the custom properties. When a sheet is present, the layout is two columns
(transcript + sheet), collapsing to one below 52rem. Without a sheet, the transcript has the only layout
column at every width; the reading-width setting can still limit its visible width.

## Character creation

An opt-in manifest `creation` section opens the shared accessible creation form
before play: names, allowed pronouns, presets and bounded ruleset stat choices.
Invalid input shows an alert and cannot start a session. Stories with a fixed
protagonist start directly. Restart keeps the active character, including
one restored from a save. Library reopening offers creation anew; loading a save
then replaces that selection with the saved character.
Custom hosts may pass `StoryPlayer.Character` with a validated selection.
See [the manifest contract](../../../docs/reference/talemark-syntax.md#optional-character-creation).

## Regression testing

Image-specific validation uses the existing test project and Node's built-in test runner:

```sh
node --test player/tests/media.test.mjs
dotnet test player/tests/Talewright.Player.E2E.Tests -c Release --filter 'FullyQualifiedName~StoryImagesTests'
python3 player/tests/run_e2e.py web --browser all --filter 'FullyQualifiedName~ImageRenderingTests'
python3 player/tests/run_e2e.py linux --filter 'FullyQualifiedName~NativeImageTests'
```

The native suite opens real image-bearing folders through the actual player and debugger
entry points, including all narrative surfaces, live image refresh/failure, retained history,
narrow layout and keyboard choice activation. Browser tests cover actual embedded images,
PNG/JPEG/WebP decoding, viewport deferral, failed/successful replacement and unsupported
archive states. Node tests cover stale stream/decode completion and URL lifetime.
Windows WebView2 and macOS WKWebView are not exercised by the Linux harness.

The shared UI is exercised against the production web host in Chromium, Firefox, and WebKit and against
the real Linux Photino host via AT-SPI. The current passage, transcript, choices, and archive input have
accessible names shared by assistive technology and the tests. Test stories are defined as C# strings and
uploaded/opened through normal user workflows; no game-state test hook is exposed.
See [testing guidance](../../../tests/README.md) for commands and the per-host coverage matrix.
