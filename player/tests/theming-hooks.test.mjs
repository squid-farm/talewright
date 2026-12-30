import test from "node:test";
import assert from "node:assert/strict";
import { readFile } from "node:fs/promises";

const guidePath = "docs/guide/organizing-your-story.md";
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
    // The Play again button must not mask a missing hook on the actual story choices.
    ["StoryChoices.razor", ".tw-choice", /\sdata-tw-choice\s*=/],
    ["CharacterSheet.razor", ".tw-sheet"],
    ["MediaView.razor", ".tw-media"],
    ["ReaderSettingsDialog.razor", ".tw-settings"],
];
const stylesheet = (await readFile(new URL("wwwroot/talewright.css", player), "utf8"))
    .replace(/\/\*[\s\S]*?\*\//g, "");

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
