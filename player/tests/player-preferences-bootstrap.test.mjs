import test from "node:test";
import assert from "node:assert/strict";
import { readFile } from "node:fs/promises";
import { runInNewContext } from "node:vm";

test("First paint falls back promptly for a long out-of-range preference integer", async () => {
    const source = await readFile(new URL(
        "../src/Talewright.Player/wwwroot/Preferences/PlayerPreferencesBootstrap.js", import.meta.url), "utf8");
    const stored = `{"version":1,"theme":"dark","textSizePercent":${"9".repeat(100_000)},"readingWidth":"wide","lineSpacing":"relaxed"}`;
    const dataset = {};
    runInNewContext(source, {
        document: { currentScript: {}, documentElement: { dataset, style: { setProperty() {} } } },
        localStorage: { getItem: () => stored },
    }, { timeout: 1_000 });

    assert.equal(dataset.twReadingWidth, "normal");
    assert.equal(dataset.twLineSpacing, "normal");
});
