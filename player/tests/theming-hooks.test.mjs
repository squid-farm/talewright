import test from "node:test";
import assert from "node:assert/strict";
import { readFile } from "node:fs/promises";

const guidePath = "docs/guide/theming-your-story.md";
const player = new URL("../src/Talewright.Player/", import.meta.url);

// Keep this compatibility baseline independent of the guide: deleting a hook from the
// docs does not stop existing story stylesheets from depending on it.
const declaredProperties = [
    "--tw-bg", "--tw-fg", "--tw-muted", "--tw-accent", "--tw-panel", "--tw-border",
    "--tw-error", "--tw-warning", "--tw-font", "--tw-ui-font",
    "--tw-base-font-size", "--tw-transcript-max-width", "--tw-transcript-line-height",
];
const fallbackProperties = [
    "--tw-toolbar-offset", "--tw-choices-margin", "--tw-scene-title-margin-top",
];
const componentHooks = [
    ["StoryStage.razor", ".tw-transcript"],
    ["TranscriptHistory.razor", ".tw-transcript"],
    ["DocumentView.razor", ".tw-paragraph"],
    ["DocumentView.razor", ".tw-speech"],
    ["DocumentView.razor", ".tw-speaker"],
    ["DocumentView.razor", ".tw-speech-body"],
    ["DocumentView.razor", ".tw-note"],
    ["StoryPassage.razor", ".tw-scene-title"],
    ["StoryPassage.razor", ".tw-chosen"],
    ["StoryChoices.razor", ".tw-choices"],
    ["StoryChoices.razor", ".tw-choice-number"],
    ["StoryChoices.razor", ".tw-choice-status"],
    ["StoryChoices.razor", ".tw-the-end"],
    // The Play again button must not mask a missing hook on the actual story choices.
    ["StoryChoices.razor", ".tw-choice", /\sdata-tw-choice\s*=/],
    ["CharacterSheet.razor", ".tw-sheet"],
    ["MediaView.razor", ".tw-media"],
    ["ReaderSettingsDialog.razor", ".tw-settings"],
];
// DocumentView derives these modifiers from the runtime's NoteKind names.
const noteKindHooks = [".tw-note-check", ".tw-note-change", ".tw-note-info"];
function markdownTableRows(markdown, header) {
    const lines = markdown.split(/\r?\n/);
    const headerIndex = lines.indexOf(header);
    assert.notEqual(headerIndex, -1, `Missing table in ${guidePath}: ${header}`);
    const rows = [];
    for (const line of lines.slice(headerIndex + 2)) {
        if (!line.startsWith("|")) break;
        rows.push(line.slice(1, -1).split("|").map(cell => cell.trim()));
    }
    return rows;
}

const stylesheet = (await readFile(new URL("wwwroot/talewright.css", player), "utf8"))
    .replace(/\/\*[\s\S]*?\*\//g, "");

test("The guide documents only pinned theming hooks", async () => {
    const guide = await readFile(guidePath, "utf8");
    const compatibilityProperties = new Set([...declaredProperties, ...fallbackProperties]);
    for (const [propertyCell] of markdownTableRows(
        guide, "| Custom property | Styles | Player default |")) {
        const property = /^`(--tw-[\w-]+)`$/.exec(propertyCell)?.[1];
        assert.ok(property, `Unrecognized custom property in ${guidePath}: ${propertyCell}`);
        assert.ok(compatibilityProperties.has(property),
            `The compatibility baseline does not cover ${property} documented in ${guidePath}.`);
    }

    const compatibilityComponents = new Set([
        ...componentHooks.map(([component, hook]) => `${component}:${hook}`),
        ...noteKindHooks.map(hook => `DocumentView.razor:${hook}`),
    ]);
    for (const [classCell, , componentCell] of markdownTableRows(
        guide, "| Class | Styles | Player component |")) {
        const hook = /^`(\.tw-[\w-]+)`$/.exec(classCell)?.[1];
        const component = /([^/()\]]+\.razor)\)/.exec(componentCell)?.[1];
        assert.ok(hook, `Unrecognized class in ${guidePath}: ${classCell}`);
        assert.ok(component, `Missing player component in ${guidePath}: ${componentCell}`);
        assert.ok(compatibilityComponents.has(`${component}:${hook}`),
            `The compatibility baseline does not cover ${hook} in ${component}, documented in ${guidePath}.`);
    }
});

test("The player stylesheet preserves the public custom properties", () => {
    const root = stylesheet.match(/(?:^|\})\s*:root\s*\{([^{}]+)\}/)?.[1] ?? "";
    const declarations = new Set(Array.from(root.matchAll(/(?:^|;)\s*(--tw-[\w-]+)\s*:/g), match => match[1]));
    const fallbacks = new Set(Array.from(stylesheet.matchAll(/\bvar\(\s*(--tw-[\w-]+)\s*,/g), match => match[1]));

    for (const hook of declaredProperties) {
        assert.ok(declarations.has(hook),
            `Breaking theming change: talewright.css no longer declares ${hook}. See ${guidePath}.`);
    }
    for (const hook of fallbackProperties) {
        assert.ok(fallbacks.has(hook),
            `Breaking theming change: talewright.css no longer uses ${hook} with a fallback. See ${guidePath}.`);
    }
});

test("Player components preserve the public classes", async () => {
    for (const [component, hook, requiredAttribute] of componentHooks) {
        const markup = (await readFile(new URL(`Components/${component}`, player), "utf8"))
            .replace(/@\*[\s\S]*?\*@|<!--[\s\S]*?-->/g, "");
        const tags = Array.from(markup.matchAll(/<[a-z][\w-]*\b(?:[^"'<>]|"[^"]*"|'[^']*')*>/g), match => match[0]);
        const hasClass = tags.some(tag =>
            (!requiredAttribute || requiredAttribute.test(tag)) &&
            /\sclass\s*=\s*(["'])(.*?)\1/s.exec(tag)?.[2].split(/\s+/).includes(hook.slice(1)));
        assert.ok(hasClass, `Breaking theming change: ${component} no longer emits ${hook}. See ${guidePath}.`);
    }
});

test("Note kind modifiers stay derived from the runtime note kinds", async () => {
    const markup = await readFile(new URL("Components/DocumentView.razor", player), "utf8");
    assert.match(markup, /class="tw-note tw-note-@note\.Kind\.ToString\(\)\.ToLowerInvariant\(\)"/,
        `Breaking theming change: DocumentView.razor no longer emits .tw-note-<kind>. See ${guidePath}.`);
    const source = await readFile(
        new URL("../../../engine/src/Talewright.Narrative/Rendering/RenderedDocument.cs", player), "utf8");
    const kinds = /public enum NoteKind\s*\{([^}]*)\}/.exec(source)?.[1]
        .replace(/\/\/\/.*$/gm, "").split(",").map(kind => kind.trim().toLowerCase()).filter(Boolean) ?? [];
    for (const hook of noteKindHooks) {
        assert.ok(kinds.includes(hook.slice(".tw-note-".length)),
            `Breaking theming change: NoteKind no longer produces ${hook}. See ${guidePath}.`);
    }
});
