const eventTypes = new Set(["start", "frame", "back", "forward", "load", "restart", "end"]);
const styleFlags = ["strong", "emphasis", "code"];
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

function requireArray(value, name) {
    if (!Array.isArray(value)) throw new TypeError(`${name} must be an array.`);
    return value;
}

function validateStyle(style) {
    if (style === null || typeof style !== "object") throw new TypeError("Rendered style must be an object.");
    for (const flag of styleFlags) {
        if (typeof style[flag] !== "boolean") throw new TypeError(`Rendered style '${flag}' must be a boolean.`);
    }
    return styleFlags.filter(flag => style[flag]).map(flag => `tw-media-${flag}`);
}

function appendInline(parent, inline) {
    const document = parent.ownerDocument;
    if (inline === null || typeof inline !== "object") throw new TypeError("Rendered inline must be an object.");

    switch (inline.kind) {
        case "text": {
            let node = document.createTextNode(requireString(inline.text, "Rendered text"));
            const style = inline.style;
            if (style === null || typeof style !== "object") throw new TypeError("Rendered text style must be an object.");
            for (const flag of styleFlags.slice().reverse()) {
                if (typeof style[flag] !== "boolean") throw new TypeError(`Rendered style '${flag}' must be a boolean.`);
                if (style[flag]) {
                    const wrapper = document.createElement(flag === "strong" ? "strong" : flag === "emphasis" ? "em" : "code");
                    wrapper.append(node);
                    node = wrapper;
                }
            }
            parent.append(node);
            return;
        }
        case "lineBreak":
            parent.append(document.createElement("br"));
            return;
        case "blankLine": {
            const line = document.createElement("br");
            line.className = "tw-blank-line";
            line.setAttribute("aria-hidden", "true");
            parent.append(line);
            return;
        }
        case "media": {
            const media = document.createElement("span");
            const classes = ["tw-media", ...validateStyle(inline.style)];
            media.className = classes.join(" ");
            if (inline.accessibility === "decorative") {
                media.setAttribute("aria-hidden", "true");
            } else if (inline.accessibility !== "descriptive") {
                throw new TypeError("Rendered media accessibility must be descriptive or decorative.");
            }
            const image = document.createElement("img");
            image.alt = inline.accessibility === "decorative" ? "" : requireString(inline.altText, "Media alt text");
            image.dataset.twMediaId = requireString(inline.mediaId, "Media id");
            media.append(image);
            parent.append(media);
            return;
        }
        default:
            throw new TypeError(`Unknown rendered inline kind '${String(inline.kind)}'.`);
    }
}

function appendInlines(parent, inlines) {
    for (const inline of requireArray(inlines, "Rendered inlines")) appendInline(parent, inline);
}

function appendSpeechParagraphs(parent, paragraphs) {
    for (const paragraph of requireArray(paragraphs, "Speech paragraphs")) {
        const inlines = requireArray(paragraph, "Speech paragraph");
        if (inlines.length === 1 && inlines[0]?.kind === "blankLine") {
            const blank = parent.ownerDocument.createElement("p");
            blank.className = "tw-blank-line";
            blank.setAttribute("aria-hidden", "true");
            blank.textContent = "\u00a0";
            parent.append(blank);
        } else {
            const line = parent.ownerDocument.createElement("p");
            line.className = "tw-line";
            appendInlines(line, inlines);
            parent.append(line);
        }
    }
}

function renderBlock(block, fragment) {
    if (block === null || typeof block !== "object") throw new TypeError("Rendered block must be an object.");
    const document = fragment.ownerDocument;
    switch (block.kind) {
        case "paragraph": {
            const paragraph = document.createElement("p");
            paragraph.className = "tw-paragraph";
            appendInlines(paragraph, block.inlines);
            fragment.append(paragraph);
            return;
        }
        case "blankLine": {
            const blank = document.createElement("p");
            blank.className = "tw-blank-line";
            blank.setAttribute("aria-hidden", "true");
            blank.textContent = "\u00a0";
            fragment.append(blank);
            return;
        }
        case "speech": {
            const speech = document.createElement("div");
            speech.className = "tw-speech";
            const speaker = document.createElement("span");
            speaker.className = "tw-speaker";
            speaker.textContent = requireString(block.speakerName, "Speaker name");
            const body = document.createElement("div");
            body.className = "tw-speech-body";
            appendSpeechParagraphs(body, block.paragraphs);
            speech.append(speaker, body);
            fragment.append(speech);
            return;
        }
        case "note": {
            const noteKind = requireString(block.noteKind, "Note kind");
            if (!["check", "change", "info"].includes(noteKind)) throw new TypeError(`Unknown note kind '${noteKind}'.`);
            const note = document.createElement("p");
            note.className = `tw-note tw-note-${noteKind}`;
            note.setAttribute("role", "status");
            note.textContent = requireString(block.text, "Note text");
            fragment.append(note);
            return;
        }
        default:
            throw new TypeError(`Unknown rendered block kind '${String(block.kind)}'.`);
    }
}

export function renderDocument(containerEl, blocks) {
    if (containerEl === null || containerEl?.nodeType !== 1 || typeof containerEl.replaceChildren !== "function") {
        throw new TypeError("containerEl must be a DOM element.");
    }
    const fragment = containerEl.ownerDocument.createDocumentFragment();
    for (const block of requireArray(blocks, "Rendered blocks")) renderBlock(block, fragment);
    containerEl.replaceChildren(fragment);
}

function createInstallation() {
    let current = null;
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
        renderDocument: { value: renderDocument },
        subscribe: {
            value: listener => {
                if (!active) throw new Error("The Talewright API is no longer active.");
                if (typeof listener !== "function") throw new TypeError("listener must be a function.");
                listeners.add(listener);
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
        const event = deepFreeze({ type, meta: current.meta, frame: current.frame });
        for (const listener of [...listeners]) {
            try {
                listener(event);
            } catch (error) {
                console.error("A window.Talewright subscriber failed.", error);
            }
        }
    }

    return {
        api: Object.freeze(installedApi),
        publishSnapshot,
        uninstall() {
            active = false;
            current = null;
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
