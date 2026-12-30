const eventTypes = new Set(["start", "frame", "back", "forward", "load", "restart", "end"]);
const emptyArray = Object.freeze([]);

let activeInstallation = null;

function deepFreeze(value) {
    if (value === null || typeof value !== "object" || Object.isFrozen(value)) return value;
    for (const child of Object.values(value)) deepFreeze(child);
    return Object.freeze(value);
}

function requireString(value, name) {
    if (typeof value !== "string") throw new TypeError(`${name} must be a string.`);
    return value;
}

function notifyListener(listener, event) {
    try {
        listener(event);
    } catch (error) {
        console.error("A window.Talewright subscriber failed.", error);
    }
}

function createInstallation() {
    let current = null;
    let currentEvent = null;
    let active = true;
    const listeners = new Set();
    const installedApi = Object.create(null);
    Object.defineProperties(installedApi, {
        apiVersion: { value: 1, enumerable: true },
        capabilities: {
            value: Object.freeze({ invoke: false, fragments: false, pluginData: false }),
            enumerable: true,
        },
        getMeta: { value: () => current?.meta ?? null },
        getCharacters: { value: () => current?.characters ?? emptyArray },
        getCharacter: {
            value: id => {
                requireString(id, "Character id");
                return current?.characters.find(character => character.id === id) ?? null;
            },
        },
        getInventory: {
            value: characterId => {
                requireString(characterId, "Character id");
                if (!current || !Object.hasOwn(current.inventories, characterId)) {
                    throw new RangeError(`Unknown character '${characterId}'.`);
                }
                return current.inventories[characterId];
            },
        },
        getState: { value: () => current?.state ?? null },
        getFrame: { value: () => current?.frame ?? null },
        subscribe: {
            value: listener => {
                if (!active) throw new Error("The Talewright API is no longer active.");
                if (typeof listener !== "function") throw new TypeError("listener must be a function.");
                listeners.add(listener);
                if (currentEvent !== null) notifyListener(listener, currentEvent);
                let subscriptionActive = true;
                return () => {
                    if (!subscriptionActive) return;
                    subscriptionActive = false;
                    listeners.delete(listener);
                };
            },
        },
    });

    function publishSnapshot(snapshot, type) {
        if (!active) throw new Error("The Talewright API is no longer active.");
        if (!eventTypes.has(type)) throw new TypeError(`Unknown Talewright event type '${type}'.`);
        if (snapshot === null || typeof snapshot !== "object") throw new TypeError("snapshot must be an object.");

        current = deepFreeze(snapshot);
        currentEvent = deepFreeze({ type, meta: current.meta, frame: current.frame });
        for (const listener of [...listeners]) notifyListener(listener, currentEvent);
    }

    return {
        api: Object.freeze(installedApi),
        publishSnapshot,
        uninstall() {
            active = false;
            current = null;
            currentEvent = null;
            listeners.clear();
        },
    };
}

export function install(snapshot, type) {
    if (activeInstallation || Object.hasOwn(window, "Talewright")) {
        throw new Error("window.Talewright is already installed.");
    }
    const installation = createInstallation();
    activeInstallation = installation;
    Object.defineProperty(window, "Talewright", {
        value: installation.api, writable: false, enumerable: true, configurable: true,
    });
    installation.publishSnapshot(snapshot, type);
}

export function publish(snapshot, type) {
    if (!activeInstallation) throw new Error("The Talewright API is not installed.");
    activeInstallation.publishSnapshot(snapshot, type);
}

export function uninstall() {
    if (!activeInstallation) return;
    const installation = activeInstallation;
    if (window.Talewright === installation.api) delete window.Talewright;
    activeInstallation = null;
    installation.uninstall();
}

export function activeApi() {
    return activeInstallation?.api ?? null;
}
