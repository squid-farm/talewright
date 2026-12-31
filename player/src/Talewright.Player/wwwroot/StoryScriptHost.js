import { activeApi } from "./TalewrightApi.js";

const owners = new Map();

function report(owner, cause, path, error) {
    if (owner.disposed && cause !== "dispose") return;
    console.error(`Talewright story script '${path}' failed (${cause}).`, error);
    owner.reporter.invokeMethodAsync("ReportFailure", cause).catch(() => { });
}

// Script listeners are tracked so unmount removes them even when a script forgets to unsubscribe.
function scriptApi(api, owner, entry) {
    return Object.freeze(Object.create(api, {
        subscribe: {
            value: listener => {
                if (owner.disposed) throw new Error("The story script is no longer mounted.");
                if (typeof listener !== "function") throw new TypeError("listener must be a function.");
                const unsubscribe = api.subscribe(event => {
                    try {
                        const result = listener(event);
                        if (result && typeof result.then === "function") {
                            result.then(undefined, error => report(owner, "listener", entry.path, error));
                        }
                    } catch (error) {
                        report(owner, "listener", entry.path, error);
                    }
                });
                entry.subscriptions.add(unsubscribe);
                return () => {
                    entry.subscriptions.delete(unsubscribe);
                    unsubscribe();
                };
            },
        },
    }));
}

function detachEntry(entry) {
    for (const unsubscribe of entry.subscriptions) unsubscribe();
    entry.subscriptions.clear();
    entry.mountPoint.remove();
}

async function disposeEntry(owner, entry) {
    try {
        if (entry.handle && typeof entry.handle.dispose === "function") await entry.handle.dispose();
    } catch (error) {
        report(owner, "dispose", entry.path, error);
    } finally {
        detachEntry(entry);
    }
}

async function mountEntry(owner, api, script) {
    let module;
    try {
        module = await import(script.url);
    } catch (error) {
        report(owner, "import", script.path, error);
        return;
    }
    if (owner.disposed) return;
    if (typeof module.mount !== "function") {
        report(owner, "missing-mount", script.path, new TypeError("The module does not export a mount function."));
        return;
    }

    const mountPoint = document.createElement("div");
    mountPoint.dataset.twStoryScript = script.path;
    mountPoint.dataset.twStoryScriptOwner = owner.id;
    document.body.append(mountPoint);
    const entry = { path: script.path, mountPoint, subscriptions: new Set(), handle: null, settled: false };
    owner.mounted.push(entry);
    try {
        entry.handle = await module.mount(scriptApi(api, owner, entry),
            Object.freeze({ mountPoint, signal: owner.controller.signal }));
    } catch (error) {
        report(owner, "mount", script.path, error);
    } finally {
        entry.settled = true;
    }
    // Unmount ran while this mount was pending, so it could not dispose the handle.
    if (owner.disposed) await disposeEntry(owner, entry);
}

export function mount(ownerId, scripts, reporter) {
    if (owners.has(ownerId)) throw new Error("Story scripts are already mounted for this owner.");
    const api = activeApi();
    if (!api) throw new Error("The Talewright API is not installed.");
    const owner = {
        id: ownerId, reporter, controller: new AbortController(), mounted: [], disposed: false,
    };
    owners.set(ownerId, owner);
    owner.done = (async () => {
        for (const script of scripts) {
            if (owner.disposed) return;
            await mountEntry(owner, api, script);
        }
    })();
}

export async function unmount(ownerId) {
    const owner = owners.get(ownerId);
    if (!owner) return;
    owners.delete(ownerId);
    owner.disposed = true;
    owner.controller.abort();
    for (const entry of [...owner.mounted].reverse()) {
        if (entry.settled) await disposeEntry(owner, entry);
        else detachEntry(entry);
    }
}
