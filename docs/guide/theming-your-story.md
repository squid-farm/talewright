# Theming your story

A story theme is a CSS file that changes how the player looks without changing
your scenes, choices, or rules. Start with one stylesheet, play your story, and
adjust the colors and layout until it feels right.

## 1. Add a stylesheet

Put a CSS file in your story folder and list it under `theme.stylesheets:` in
`story.talewright.yaml`:

```text
my-story/
  story.talewright.yaml
  main.tale
  styles/
    theme.css
```

```yaml
theme:
  stylesheets:
    - styles/theme.css
```

Paths are relative to the story folder, use `/` separators, and must point to
existing `.css` files. They are case-sensitive. List more than one file when
you want to split a theme into parts; the player loads them in the order
listed. Each story stylesheet loads after the player's `talewright.css`, so
your declarations can restyle the player.

For a complete starting point, copy either the [Lantern theme](theme-examples/lantern)
or the [Sea Glass theme](theme-examples/sea-glass) folder, then edit its
`styles/theme.css`. Both examples are complete, runnable stories; a compiler
test checks each manifest, story, and declared stylesheet path.

## 2. Try it in each player

The same story stylesheet works in each of these places:

| Where you play | How to open the story | Theme behavior |
| --- | --- | --- |
| Folder play | Run `talewright run my-story` or use **Talewright: Run Story** in VS Code. | Loads the CSS files from the story folder. |
| Story ZIP | Publish with `talewright publish my-story --output my-story.zip`, then choose **Open a story file** in the [web player](https://play.trytalewright.com/). | The ZIP keeps the story's CSS and relative folders; the uploaded story gets the same theme. |
| Author Debugger | Run `talewright debug my-story` or open it from VS Code. | Uses the story's theme in the playtest views. The Debugger reloads accepted story edits; after changing CSS, reload or restart the story from source to see the new stylesheet. |
| Published web game | Publish with `talewright publish my-story -a --target web --output my-game.zip`. | The published player loads the same ordered stylesheets. Deploy all files from the ZIP together, including `story/`. |
| Published desktop game | Publish with `talewright publish my-story -a --target desktop --output my-game.zip`. | The desktop game loads the same ordered stylesheets. Keep the extracted game files together. |

The Debugger automatically adopts accepted edits to story text and settings
files, but it does not watch stylesheet contents. Explicitly reload or restart
the story after saving CSS. If you publish a story ZIP, make a fresh ZIP after
editing; the web player does not watch your folder.

In a published game, the publisher includes declared stylesheets and assigns
each asset a content-hash URL. Publish again and deploy the updated `index.json`
and story assets together when a theme changes. See
[Sharing your story](sharing-your-story.md) for the full publishing steps.

## 3. Choose colors for light and dark

The reader can choose **System**, **Light**, or **Dark** in reader settings.
Use the CSS `light-dark()` color function so your theme follows that choice.
The player's stylesheet sets the page's color scheme from the reader's
selection; don't set a fixed `color-scheme: light` or `color-scheme: dark`
unless you intentionally want to ignore that choice.

For example, the Lantern theme pairs a warm paper palette with readable
foreground colors in both modes:

```css
:root {
  --tw-bg: light-dark(#fff6df, #211c16);
  --tw-fg: light-dark(#2b1d0e, #fff0cf);
  --tw-muted: light-dark(#5d4a36, #d0c3a9);
  --tw-accent: light-dark(#803900, #ffbf69);
  --tw-panel: light-dark(#f1e2bb, #30291f);
  --tw-border: light-dark(#735f41, #71634e);
}
```

Keep text and controls distinguishable against their backgrounds in both
palettes. The included examples show two complete color treatments:
[warm lantern light](theme-examples/lantern/styles/theme.css) and
[cool sea glass](theme-examples/sea-glass/styles/theme.css). These
screenshots show each published example in the reader's light and dark modes:

| Theme | Light | Dark |
| --- | --- | --- |
| Lantern | ![The Lantern Keeper in light mode: warm paper background, dark brown text, italic dialogue in tan panels with a brown left border, and rounded pill-shaped choices.](../images/theme-lantern-light.png) | ![The Lantern Keeper in dark mode: near-black background, cream text, dialogue panels with an amber left border, and rounded pill-shaped choices.](../images/theme-lantern-dark.png) |
| Sea Glass | ![The Glass Tide in light mode: pale aqua background, deep teal text, dialogue in fully outlined rounded panels with uppercase speaker names, and choices with thick borders.](../images/theme-sea-glass-light.png) | ![The Glass Tide in dark mode: dark teal background, pale text, outlined dialogue panels with bright aqua speaker names, and thick-bordered choices.](../images/theme-sea-glass-dark.png) |

## Reader preferences and the CSS cascade

Reader settings are applied to the document root as attributes:

| Attribute | What the reader chooses |
| --- | --- |
| `data-tw-theme` | `system`, `light`, or `dark` |
| `data-tw-text-size` | Text-size percentage: `100`, `125`, `150`, `175`, or `200` |
| `data-tw-reading-width` | `narrow`, `normal`, or `wide` |
| `data-tw-line-spacing` | `compact`, `normal`, or `relaxed` |
| `data-tw-reduced-motion` | `system` or `reduce` |
| `data-tw-hide-mechanical-notes` | Whether to hide mechanical notes (`true` or `false`) |

These are reader-selected defaults, not a protected layer above story CSS.
Your stylesheet loads later than the player's stylesheet, but the normal CSS
cascade still applies: specificity wins before source order, and inline styles
can beat ordinary stylesheet rules. For example, the player sets the
`--tw-base-font-size` custom property inline for the text-size setting. A
theme rule that overrides a preference may need to match its attribute
selector; overriding an inline value requires `!important`.

Prefer to let the reader's settings work. Don't use `!important` to defeat
reduced-motion settings, hide controls, or make text harder to resize. Test
your theme with different text sizes, widths, spacing, and reduced motion
selected.

## Custom properties and stable classes

These custom properties are the supported theme values. “Declared” means the
player sets a default on the document root. “Fallback” means the player uses
the value where needed if no theme has supplied one.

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
| `--tw-font` | Story text and character-sheet heading font | Declared |
| `--tw-ui-font` | Interface font | Declared |
| `--tw-base-font-size` | Base text size | Declared |
| `--tw-transcript-max-width` | Transcript reading width | Declared |
| `--tw-transcript-line-height` | Transcript line spacing | Declared |
| `--tw-toolbar-offset` | Space reserved for the toolbar when scrolling or positioning the sheet | Fallback |
| `--tw-choices-margin` | Margin around the choice list | Fallback |
| `--tw-scene-title-margin-top` | Space above a scene title | Fallback |

The player also provides these stable class hooks. Other player classes may
change. The screenshot shows where the main story hooks appear; `.tw-sheet`,
`.tw-media`, and `.tw-settings` mark the character sheet, story images, and
reader settings dialog.

![Screenshot of the Lantern example in the player, with each stable hook outlined and labeled: .tw-transcript surrounds the story, .tw-scene-title marks the scene title, .tw-paragraph marks a narration paragraph, .tw-speech marks a character's dialogue block, .tw-speaker marks the name Old Tam, .tw-speech-body marks Mara's spoken line, and .tw-choice marks a story choice.](../images/theme-hooks.png)

| Class | Styles | Player component |
| --- | --- | --- |
| `.tw-transcript` | Current story transcript | [Story stage](../../player/src/Talewright.Player/Components/StoryStage.razor) |
| `.tw-transcript` | Recorded history transcript | [Transcript history](../../player/src/Talewright.Player/Components/TranscriptHistory.razor) |
| `.tw-scene-title` | Scene title | [Story passage](../../player/src/Talewright.Player/Components/StoryPassage.razor) |
| `.tw-paragraph` | Story paragraphs | [Story document](../../player/src/Talewright.Player/Components/DocumentView.razor) |
| `.tw-speech` | A character's dialogue block | [Story document](../../player/src/Talewright.Player/Components/DocumentView.razor) |
| `.tw-speaker` | The speaking character's name | [Story document](../../player/src/Talewright.Player/Components/DocumentView.razor) |
| `.tw-speech-body` | The spoken lines | [Story document](../../player/src/Talewright.Player/Components/DocumentView.razor) |
| `.tw-note` | Mechanical notes, such as skill-check results and gained items | [Story document](../../player/src/Talewright.Player/Components/DocumentView.razor) |
| `.tw-note-check` | Skill-check result note | [Story document](../../player/src/Talewright.Player/Components/DocumentView.razor) |
| `.tw-note-change` | Stat, item, or faction change note | [Story document](../../player/src/Talewright.Player/Components/DocumentView.razor) |
| `.tw-note-info` | Other player notes | [Story document](../../player/src/Talewright.Player/Components/DocumentView.razor) |
| `.tw-chosen` | The reader's earlier choice, shown in the transcript | [Story passage](../../player/src/Talewright.Player/Components/StoryPassage.razor) |
| `.tw-choices` | List of story choices | [Story choices](../../player/src/Talewright.Player/Components/StoryChoices.razor) |
| `.tw-choice` | Story choice buttons | [Story choices](../../player/src/Talewright.Player/Components/StoryChoices.razor) |
| `.tw-choice-number` | A choice's number | [Story choices](../../player/src/Talewright.Player/Components/StoryChoices.razor) |
| `.tw-choice-status` | The **(Unavailable)** label on a choice the reader can't take | [Story choices](../../player/src/Talewright.Player/Components/StoryChoices.razor) |
| `.tw-the-end` | The ending marker | [Story choices](../../player/src/Talewright.Player/Components/StoryChoices.razor) |
| `.tw-sheet` | Character sheet | [Character sheet](../../player/src/Talewright.Player/Components/CharacterSheet.razor) |
| `.tw-media` | Story media wrapper | [Media view](../../player/src/Talewright.Player/Components/MediaView.razor) |
| `.tw-settings` | Reader settings dialog | [Reader settings](../../player/src/Talewright.Player/Components/ReaderSettingsDialog.razor) |

The player also uses `.tw-choice` for its own buttons, such as **Play again**
and the buttons in reader settings. To style only story choices, use
`.tw-choice[data-tw-choice]`. A choice the reader can't take is a disabled
button, so style it with `.tw-choice:disabled`. Bold and italic story text use
ordinary `strong` and `em` elements; select them inside the transcript, for
example `.tw-transcript em`.

The **Hide mechanical notes** reader setting hides every `.tw-note`. Don't
override that setting with `display` rules on notes.

For example, a theme can change the transcript width and give choices a
visible keyboard-focus outline:

```css
:root {
  --tw-transcript-max-width: 58rem;
}

.tw-choice[data-tw-choice]:focus-visible {
  outline: 3px solid var(--tw-accent);
  outline-offset: 3px;
}
```

### Styling dialogue

Each line of dialogue written as `> who: text` appears in a `.tw-speech` block.
Its `.tw-speaker` shows the character's name, and `.tw-speech-body` contains
the spoken lines. By default, dialogue uses `--tw-panel` for its background,
`--tw-accent` for the speaker name and left border, and `--tw-ui-font` for the
speaker name, so a palette change already restyles it. Use the classes for
shape and typography. The Lantern example sets dialogue apart like this:

```css
.tw-speech {
  border-left-width: 4px;
  border-radius: 0 0.75rem 0.75rem 0;
}

.tw-speaker {
  font-family: var(--tw-font);
  font-size: 0.85rem;
  letter-spacing: 0.04em;
}

.tw-speech-body {
  font-style: italic;
}
```

These hooks style all dialogue the same way. The player does not currently
mark which character is speaking, so a stylesheet can't give each character
a different look.

## Images, imports, and story ZIPs

CSS references are relative to the CSS file that contains them. Use `url()` for
supported story images and `@import` for another CSS file:

```css
/* In styles/theme.css */
@import "buttons.css";

.tw-transcript {
  background-image: url("../images/parchment.png");
}
```

For this example, put the image at `images/parchment.png` inside the story
folder. Put `buttons.css` beside `theme.css` in `styles/`.

Supported story image formats are PNG, JPEG, and WebP (`.png`, `.jpg`,
`.jpeg`, `.webp`). References must stay inside the story folder and paths are
case-sensitive. Imported stylesheets can import other story stylesheets; the
player resolves them in every host. Imports cannot form a cycle or nest more
than 16 levels deep. List only the entry stylesheets under
`theme.stylesheets:`; imported files are included automatically when you
publish.

Absolute `http:` and `https:` URLs, `data:` URLs, and fragment-only references
such as `#texture` are left unchanged. A relative custom font file is not
supported yet; use fonts available on the reader's device. The player reports
missing, unsafe, unsupported, cyclic, or too-deep references in its diagnostic
report.

A themed story ZIP contains its manifest, `.tale` files, story stylesheets,
imported stylesheets, and supported images in their folders. Publishing a
story ZIP keeps those files together. See
[Adding images to your story](writing-stories.md#images) for image guidance.

## Accessibility checklist

- Check text, links, buttons, and borders for adequate contrast in both light
  and dark palettes.
- Keep a visible `:focus-visible` outline for keyboard users. Check every
  interactive control you style.
- Test at the largest reader text size and at a narrow reading width. Let long
  words and paragraphs wrap instead of clipping.
- Respect reduced motion. Avoid essential movement, and don't override the
  reader's reduced-motion choice.
- Test forced-colors mode. Prefer system colors for important outlines and
  borders when the reader's operating system requests forced colors.
- Don't hide or cover player controls, reader settings, or story text.

For a wider accessibility review, test with a keyboard and a screen reader as
well as checking color contrast.

## Troubleshooting

### The story says a stylesheet is invalid

Check `theme.stylesheets:` in `story.talewright.yaml`. Each entry must be a
unique, existing, relative `.css` path using `/` separators. Don't include
`..`, a drive letter, a URL, a query, or a fragment. Paths are case-sensitive.
The compiler reports invalid entries as **TW4008**; see the
[diagnostic reference](../reference/diagnostics.md).

### The stylesheet loads but a rule has no effect

Check the browser's spelling and capitalization for the property or stable
class. For a reader preference, use a selector with matching specificity and
remember that an inline style can win over an ordinary stylesheet rule. Try
one declaration at a time and test it with the reader's settings enabled.

### An image or imported file is missing

Resolve the path from the stylesheet's own folder, then check every directory
and filename for capitalization. Keep the target inside the story folder and
use a supported image format. A relative font file is not supported.

### A theme did not change after saving

For folder play, reopen or reload the story. In the Author Debugger, explicitly
reload or restart from source after a CSS-only edit. For a story ZIP, build and
open a fresh ZIP. For a published game, publish again and deploy the new
`index.json` and all files under `story/` together; their URLs use content
hashes so a new stylesheet has a new URL.

### The player reports a stylesheet warning

Open the player's diagnostics and look for **Load story stylesheet**. The
report describes causes such as a missing file, unsupported reference,
network/storage failure, import cycle, or import-depth limit. Fix the source
path or reference and reload the story.

## CSS and scripts are different

Story CSS is data, not JavaScript, but it is **not sandboxed**. It can restyle
the whole player, obscure controls, and override accessibility-related styles
when its selectors or `!important` rules win the cascade. CSS can also request
external resources through absolute URLs. Open stories only from authors you
trust, and don't use a theme to defeat reader preferences.

Story scripts are a separate feature with separate loading rules; read
[Declare story scripts](organizing-your-story.md#declare-story-scripts) for
those rules. A stylesheet does not execute a story script.
