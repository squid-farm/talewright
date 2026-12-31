import test from "node:test";
import assert from "node:assert/strict";

const elements = new Set();
globalThis.window = globalThis;
globalThis.document = {
    createElement: () => {
        const element = { dataset: {}, remove: () => elements.delete(element) };
        return element;
    },
    body: { append: element => elements.add(element) },
};

const api = await import("../src/Talewright.Player/wwwroot/TalewrightApi.js");
const host = await import("../src/Talewright.Player/wwwroot/StoryScriptHost.js");
const snapshot = { meta: { title: "Test" }, characters: [], inventories: {}, state: {}, frame: { scene: "start" } };
let ownerCount = 0;
let moduleCount = 0;

function script(path, body) {
    // A unique comment makes every module URL, and therefore every module instance, distinct.
    return { path, url: `data:text/javascript,${encodeURIComponent(`// ${++moduleCount}\n${body}`)}` };
}

function reporter() {
    const causes = [];
    return { causes, invokeMethodAsync: async (method, cause) => { assert.equal(method, "ReportFailure"); causes.push(cause); } };
}

async function mounted(scripts, failures = reporter()) {
    const id = `owner-${++ownerCount}`;
    globalThis.events = [];
    host.mount(id, scripts, failures);
    await new Promise(resolve => setTimeout(resolve, 50));
    return { id, failures };
}

test.beforeEach(() => api.install(snapshot, "start"));
test.afterEach(() => api.uninstall());

test("Scripts mount in declared order and dispose in reverse with an aborted signal", async () => {
    const lifecycle = path => `export function mount(api, host) {
        events.push("mount ${path}:" + api.apiVersion + ":" + host.mountPoint.dataset.twStoryScript);
        return { dispose() { events.push("dispose ${path}:" + host.signal.aborted); } };
    }`;
    const { id, failures } = await mounted([script("a.js", lifecycle("a")), script("b.js", lifecycle("b"))]);
    assert.deepEqual(events, ["mount a:1:a.js", "mount b:1:b.js"]);
    assert.equal(elements.size, 2);

    await host.unmount(id);

    assert.deepEqual(events.slice(2), ["dispose b:true", "dispose a:true"]);
    assert.equal(elements.size, 0);
    assert.deepEqual(failures.causes, []);
});

test("A failing script is reported without stopping later scripts", async () => {
    const original = console.error;
    console.error = () => { };
    try {
        const { id, failures } = await mounted([
            script("syntax.js", "export function mount( {"),
            script("missing.js", "export const value = 1;"),
            script("throws.js", "export function mount() { throw new Error('boom'); }"),
            script("listener.js", `export function mount(api) {
                api.subscribe(() => { throw new Error('listener'); });
                return { dispose() { throw new Error('dispose'); } };
            }`),
            script("ok.js", "export function mount() { events.push('ok'); }"),
        ]);
        assert.deepEqual(events, ["ok"]);
        await host.unmount(id);
        assert.deepEqual(failures.causes, ["import", "missing-mount", "mount", "listener", "dispose"]);
        assert.equal(elements.size, 0);
    } finally {
        console.error = original;
    }
});

test("Unmount removes subscriptions a script forgot to release", async () => {
    const { id } = await mounted([script("leak.js",
        "export function mount(api) { api.subscribe(event => events.push(event.type)); }")]);
    assert.deepEqual(events, ["start"]);

    await host.unmount(id);
    api.publish(snapshot, "frame");

    assert.deepEqual(events, ["start"]);
});

test("A mount still pending at unmount is disposed once it settles", async () => {
    globalThis.release = null;
    const id = `owner-${++ownerCount}`;
    globalThis.events = [];
    host.mount(id, [script("slow.js", `export async function mount(api, host) {
        api.subscribe(event => events.push(event.type));
        await new Promise(resolve => { release = resolve; });
        return { dispose() { events.push("dispose:" + host.signal.aborted); } };
    }`), script("never.js", "export function mount() { events.push('never'); }")], reporter());
    while (!globalThis.release) await new Promise(resolve => setTimeout(resolve, 5));

    await host.unmount(id);
    assert.equal(elements.size, 0);
    api.publish(snapshot, "frame");
    release();
    await new Promise(resolve => setTimeout(resolve, 50));

    assert.deepEqual(events, ["start", "dispose:true"]);
    assert.equal(elements.size, 0);
});
