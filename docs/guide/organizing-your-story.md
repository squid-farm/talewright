# Organizing your story

Start small. You can keep all your story settings and characters in one file,
then split them up when scrolling starts to get in the way. Both layouts work
the same way: choose whichever is easier to write.

To keep a name or other recurring text the same everywhere, see
[names and recurring text](authoring-recipes.md#change-a-character-or-ship-name-in-one-place).
For arithmetic compatibility and migration, see [Talemark language versions](language-versions.md).

## A small story: two files

Make a folder called `night-ferry` with these two files:

```text
night-ferry/
  story.talewright.yaml
  story.tale
```

**story.talewright.yaml**

```yaml
game:
  id: night-ferry
  title: The Night Ferry
  start: dock

characters:
  player: { first-name: Ada, inventory: [coin] }
  ferryman: { first-name: Wick }

items:
  coin: { name: silver coin }
```

**story.tale**

```tale
=== dock
@title The Dock

> ferryman: Crossing tonight, {player:first-name}?

* [Pay with your silver coin] (requires player has coin) { take player coin } -> crossing
* [Walk away] -> END

=== crossing
@title The Crossing

The boat slides into the dark.
-> END
```

That's enough to play. Follow [Your first story](first-story.md) for checking,
playing, and adding more choices.

## As it grows: move related things together

Keep `story.talewright.yaml` at the top of your story folder. Put extra settings
files in subfolders, and give them names ending in `.talewright.yaml`.

Here's the same story split into smaller files:

```text
night-ferry/
  story.talewright.yaml
  characters/
    player.talewright.yaml
  harbour/
    ferry.talewright.yaml
  chapters/
    story.tale
```

**story.talewright.yaml**

```yaml
game:
  id: night-ferry
  title: The Night Ferry
  start: dock
```

**characters/player.talewright.yaml**

```yaml
characters:
  player: { first-name: Ada, inventory: [coin] }
```

**harbour/ferry.talewright.yaml**

```yaml
characters:
  ferryman: { first-name: Wick }

items:
  coin: { name: silver coin }
```

Move the earlier `story.tale` into `chapters/` without changing its text.
Ada still carries the coin, Wick still speaks, and the choices still lead to
the same scenes.

When you separate the playable character, `characters/player.talewright.yaml`
is a useful name. It isn't compulsory. A file can contain several characters,
or mix characters, items, factions, flags, and variables, as the ferry file does.
You don't need a folder for every kind of thing.

## Names don't change how the story works

- **Move, don't copy.** After moving a character or item into another file,
  remove its old declaration. Giving two characters the same id is an error,
  not a way to replace one.
- **Keep `game:` in the top-level file.** Title, starting scene, rules, and
  character-creation settings stay under `game:` in `story.talewright.yaml`.
- **Keep one `story.talewright.yaml`.** Don't put another file with that name
  in a subfolder; it won't create a separate story.
- **Keep names unique across the story.** A character named `ferryman` is still
  `ferryman` wherever you put its file. A folder doesn't make characters private,
  add a prefix to their names, or create a scene you can send a choice to.
  Write a scene in a `.tale` file to make a new destination.
- **Use the full ending.** `ferry.talewright.yaml` is read; `ferry.yaml` and
  `ferry.talewright.yml` aren't. Keep `.talewright.yaml` lowercase.
  Reserve that ending for Talewright story settings, not notes or files for
  other tools.

Talewright reads all the story's `.tale` files and supporting settings files.
You don't need to list them or arrange filenames so one loads first. For example,
the player's inventory can name an item in a different file.

## Keep triggers together: order matters

**Put your `triggers:` list in `story.talewright.yaml`, in the order you want
Talewright to check it.** Triggers can change facts that later triggers check,
so changing their order can change what happens.

For example, the first trigger below sets a flag that the second one checks.
Add this whole list to either layout's top-level file:

```yaml
triggers:
  - id: notice-payment
    when: not player has coin
    do: set flag:paid
    once: true
  - id: count-payment
    when: flag:paid
    do: var:crossings += 1
    once: true
```

Only one file may contain `triggers:`. If you do move the whole list to another
settings file, don't split it across files: file names don't control the order.

## Declare story stylesheets

List CSS files under `theme.stylesheets:` in the order they should load.
Paths are relative to the story folder and must name existing `.css` files:

```yaml
theme:
  stylesheets:
    - styles/base.css
    - styles/dark-parchment.css
```

The compiler validates and preserves this ordered list. Folder play, ZIP uploads,
embedded stories, published games, and the Author Debugger apply these
stylesheets in order.

## Declare story scripts

List existing JavaScript modules under the top-level `scripts:` key in the order
they should be mounted:

```yaml
scripts:
  - scripts/ambient-audio.js
  - scripts/passage-effects.js
```

Paths are relative to the story folder and must use `.js` (not `.mjs`). Each
module exports a `mount` function. The player imports the modules in the listed
order after the story starts and calls `mount(api, host)`:

```js
export function mount(api, host) {
  const unsubscribe = api.subscribe(event => {
    host.mountPoint.textContent = event.frame?.scene ?? "";
  });
  return { dispose: unsubscribe };
}
```

`api` is the read-only `window.Talewright` API. `host.mountPoint` is an element
the script may fill, and `host.signal` is an `AbortSignal` that aborts when the
story is closed, replaced or the reader returns to the library. Return an object
with a `dispose()` method to clean up; the player disposes scripts in reverse
order and removes their mount points and `subscribe` listeners. A script that
fails to load or throws is reported in the player's diagnostics without
stopping the story or later scripts.

Published web and desktop games run their bundled scripts. In a published web
game, a relative `import` can load another bundled module; publishing includes
only the `.js` files listed under `scripts:`. Each listed file is also mounted
separately, and a relative import does not inherit the importing module's
cache-version query. Desktop and Debugger scripts use Blob URLs, which do not
support relative imports. For a game that also runs there, keep shared code in
the same file or bundle it into the script before publishing.

The desktop player and the Author Debugger (`talewright debug`) also run local
story scripts by default. Open only stories you trust. The Debugger replaces
scripts when it accepts a reload and leaves them running if compilation fails.
The generic web player does not run scripts from uploaded ZIPs; it shows a
notice instead.

## Styling the player

Themes can set these custom properties:

| Custom property | Styles | Player default |
| --- | --- | --- |
| `--tw-bg` | Page background | Declared |
| `--tw-fg` | Main text | Declared |
| `--tw-muted` | Secondary text | Declared |
| `--tw-accent` | Links and other highlighted elements | Declared |
| `--tw-panel` | Panel and button backgrounds | Declared |
| `--tw-border` | Borders and dividers | Declared |
| `--tw-error` | Errors | Declared |
| `--tw-warning` | Warnings | Declared |
| `--tw-font` | Story text font | Declared |
| `--tw-ui-font` | Interface font | Declared |
| `--tw-base-font-size` | Base text size | Declared |
| `--tw-transcript-max-width` | Transcript reading width | Declared |
| `--tw-transcript-line-height` | Transcript line spacing | Declared |
| `--tw-toolbar-offset` | Space reserved for the toolbar when scrolling or positioning the sheet | Fallback |
| `--tw-choices-margin` | Margin around the choice list | Fallback |
| `--tw-scene-title-margin-top` | Space above a scene title | Fallback |

Declared defaults are set on the document root. A fallback is used where the stylesheet reads
the property if no value has been set; the player also sets the toolbar offset when it measures the toolbar.

These classes are stable styling hooks. Other player classes may change.

| Class | Styles | Player component |
| --- | --- | --- |
| `.tw-transcript` | Current story transcript | [Story stage](../../player/src/Talewright.Player/Components/StoryStage.razor) |
| `.tw-transcript` | Recorded history transcript | [Transcript history](../../player/src/Talewright.Player/Components/TranscriptHistory.razor) |
| `.tw-paragraph` | Story paragraphs | [Story document](../../player/src/Talewright.Player/Components/DocumentView.razor) |
| `.tw-choice` | Story choice buttons | [Story choices](../../player/src/Talewright.Player/Components/StoryChoices.razor) |
| `.tw-sheet` | Character sheet | [Character sheet](../../player/src/Talewright.Player/Components/CharacterSheet.razor) |
| `.tw-media` | Story media wrapper | [Media view](../../player/src/Talewright.Player/Components/MediaView.razor) |
| `.tw-settings` | Reader settings dialog | [Reader settings](../../player/src/Talewright.Player/Components/ReaderSettingsDialog.razor) |

Reader settings are applied on the document root as `data-tw-theme`,
`data-tw-text-size`, `data-tw-hide-mechanical-notes`,
`data-tw-reading-width`, `data-tw-line-spacing`, and `data-tw-reduced-motion`.
These settings provide reader-selected defaults, but they are not guaranteed
to override story CSS. Story stylesheets load after the player's stylesheet,
so normal CSS specificity and source-order rules decide which style wins. This
lets you theme freely, but a theme can conflict with a reader's chosen settings.
Story CSS is not sandboxed: selectors using `!important` can also override
accessibility styles. Check your theme with reader settings enabled and consider
how each choice affects accessibility.

Story CSS may use `url()` for files in the story's `images/` folder (`.png`,
`.jpg`, `.jpeg`, and `.webp`) and `@import` for other `.css` files in the story.
For example, `styles/theme.css` can use `url("../images/parchment.png")` and
`@import "buttons.css";`. Paths are case-sensitive and must stay inside the
story folder. Imports cannot form cycles or nest more than 16 levels deep.
Publishing includes imported story stylesheets automatically; only list the
entry stylesheets under `theme.stylesheets:`.

Absolute `https:` and `http:` URLs, `data:` URLs, and fragment-only references
(`#id`) are left unchanged. Custom font files are not supported yet. Invalid,
missing, and unsupported references are disabled and reported in the player
diagnostics.

## After moving files

Check and reopen your story as you normally would. If you're using the Author
Debugger, restart the story after changing settings files. Keep the whole folder
together when [sharing your story](sharing-your-story.md).

## The Lost Relic: chapters and related characters

[The Lost Relic](../../samples/LostRelic) keeps shared expedition settings in
one root file and builds features across four chapters:

```text
LostRelic/
  story.talewright.yaml
  chapters/
    01-camp.tale
    02-trail.tale
    03-temple.tale
    04-endings.tale
  dream/
    dream.talewright.yaml
    dream.tale
  images/
```

The root settings file holds the game rules, the player, the guide Tomas, the
trail items, the guild and every trigger. The optional dream route keeps its own
characters, item, variables and flag in `dream/dream.talewright.yaml`, next to its
scenes.

The same rules as the ferry example apply. The `dream/` folder doesn't make its
names private: camp scenes can still mention `{ines:name}`, and the dream can
mention `{guide:first-name}`. The scene names start with `camp.`, `trail.`,
`temple.` and `ending.` because the author chose them that way, not because of
the folders. See the [sample feature map](../../samples/README.md#feature-map)
to find each feature.

For all available settings, see the [syntax reference](../reference/talemark-syntax.md#1-storytalewrightyaml).
