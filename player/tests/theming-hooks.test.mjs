import test from "node:test";
import assert from "node:assert/strict";
import { readFile } from "node:fs/promises";

const guidePath = "docs/guide/organizing-your-story.md";
const guideUrl = new URL(`../../${guidePath}`, import.meta.url);
const stylesheet = (await readFile(new URL("../src/Talewright.Player/wwwroot/talewright.css", import.meta.url), "utf8"))
    .replace(/\/\*[\s\S]*?\*\//g, "");
const guide = await readFile(guideUrl, "utf8");

function documentedHooks(heading, prefix) {
    const table = guide.split(`| ${heading} |`)[1]?.split(/\r?\n\r?\n/)[0] ?? "";
    const rows = table.split(/\r?\n/).slice(2);
    assert.ok(rows.length > 0, `${guidePath} must list ${heading.toLowerCase()} hooks.`);
    return rows.map(row => {
        const [, name, , target] = row.split("|").map(cell => cell.trim());
        assert.ok(name?.startsWith(`\`${prefix}`) && name.endsWith("`") && target,
            `Invalid hook row in ${guidePath}: ${row}`);
        return [name.slice(1, -1), target];
    });
}

test("The player stylesheet supports every documented custom property", () => {
    const root = stylesheet.match(/(?:^|\})\s*:root\s*\{([^{}]+)\}/)?.[1] ?? "";
    const declarations = new Set(Array.from(root.matchAll(/(?:^|;)\s*(--tw-[\w-]+)\s*:/g), match => match[1]));
    const fallbacks = new Set(Array.from(stylesheet.matchAll(/\bvar\(\s*(--tw-[\w-]+)\s*,/g), match => match[1]));

    for (const [hook, defaultKind] of documentedHooks("Custom property", "--tw-")) {
        assert.ok(defaultKind === "Declared" || defaultKind === "Fallback",
            `Unknown default for ${hook} in ${guidePath}: ${defaultKind}`);
        assert.ok((defaultKind === "Declared" ? declarations : fallbacks).has(hook),
            `talewright.css is missing the ${defaultKind.toLowerCase()} default for ${hook} documented in ${guidePath}.`);
    }
});

test("Player components emit every documented class", async () => {
    for (const [hook, target] of documentedHooks("Class", ".tw-")) {
        const component = target.match(/^\[[^\]]+\]\(([^)]+\.razor)\)$/)?.[1];
        assert.ok(component, `${hook} in ${guidePath} must link to its player component.`);
        const markup = (await readFile(new URL(component, guideUrl), "utf8"))
            .replace(/@\*[\s\S]*?\*@|<!--[\s\S]*?-->/g, "");
        const tags = Array.from(markup.matchAll(/<[a-z][\w-]*\b(?:[^"'<>]|"[^"]*"|'[^']*')*>/g), match => match[0]);
        // The Play again button must not mask a missing hook on the actual story choices.
        const elements = component.endsWith("/StoryChoices.razor")
            ? tags.filter(tag => /\sdata-tw-choice\s*=/.test(tag))
            : tags;
        const hasClass = elements.some(tag =>
            /\sclass\s*=\s*(["'])(.*?)\1/s.exec(tag)?.[2].split(/\s+/).includes(hook.slice(1)));
        assert.ok(hasClass, `${component.split("/").at(-1)} does not emit ${hook} documented in ${guidePath}.`);
    }
});
