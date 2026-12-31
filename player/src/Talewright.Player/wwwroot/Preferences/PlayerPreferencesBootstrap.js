(() => {
    const readingLayout = /* reading-layout:start */ {
        "readingWidth": { "values": ["narrow", "normal", "wide"], "fallback": "normal", "dataset": "twReadingWidth" },
        "lineSpacing": { "values": ["compact", "normal", "relaxed"], "fallback": "normal", "dataset": "twLineSpacing" }
    } /* reading-layout:end */;

    function applyReadingLayout(name, value, strict = false) {
        const option = readingLayout[name];
        if (!option.values.includes(value)) {
            if (strict) {
                throw new TypeError(`Unknown player ${name} '${value}'.`);
            }
            value = option.fallback;
        }
        document.documentElement.dataset[option.dataset] = value;
    }

    function readLayoutFields(json) {
        const keys = [];
        let depth = 0;
        // Preserve every root property and mark non-integer number spellings before JSON.parse loses them.
        const layoutJson = json.replace(/"(?:[^"\\]|\\.)*"([ \t\r\n]*:)?|-?(?:0|[1-9][0-9]*)(?:\.[0-9]+)?(?:[eE][+-]?[0-9]+)?|[{}\[\]]/g,
            (token, separator) => {
                if (token.startsWith('"')) {
                    if (depth === 1 && separator) {
                        const index = keys.length;
                        keys.push(JSON.parse(token.slice(0, -separator.length)).toLowerCase());
                        return `"${index}":`;
                    }
                } else if (token === "{" || token === "[") {
                    depth++;
                } else if (token === "}" || token === "]") {
                    depth--;
                } else if (/[.eE]/.test(token)) {
                    return "{}";
                }
                return token;
            });
        const values = JSON.parse(layoutJson);
        const isInt32 = value => {
            const number = typeof value === "string" && /^[+-]?[0-9]+$/.test(value) ? Number(value) : value;
            return Number.isInteger(number) && number >= -2147483648 && number <= 2147483647;
        };
        const isString = value => typeof value === "string";
        const validators = {
            version: isInt32,
            theme: isString,
            textsizepercent: isInt32,
            hidemechanicalnotes: value => typeof value === "boolean",
            readingwidth: isString,
            linespacing: isString,
            reducedmotion: isString,
        };
        const fields = {};
        for (const [index, key] of keys.entries()) {
            if (Object.hasOwn(validators, key)) {
                const value = values[index];
                if (value !== null && !validators[key](value)) {
                    console.warn("Stored player preferences are malformed; using default reading layout.");
                    return null;
                }
                fields[key] = value;
            }
        }
        return fields;
    }

    globalThis[Symbol.for("Talewright.Player.applyReadingLayout")] = applyReadingLayout;
    // The live module imports this script for the shared rule, not to reread storage.
    if (!document.currentScript) {
        return;
    }

    let theme = "system";
    let textSizePercent = 100;
    let hideMechanicalNotes = false;
    let readingWidth;
    let lineSpacing;
    let reducedMotion = "system";
    try {
        const value = localStorage.getItem("talewright.player.preferences");
        if (value !== null) {
            const preferences = JSON.parse(value);
            if (preferences?.version === 1 && ["system", "light", "dark"].includes(preferences.theme)) {
                theme = preferences.theme;
                if ([100, 125, 150, 175, 200].includes(preferences.textSizePercent)) {
                    textSizePercent = preferences.textSizePercent;
                }
                if (typeof preferences.hideMechanicalNotes === "boolean") {
                    hideMechanicalNotes = preferences.hideMechanicalNotes;
                }
                if (["system", "reduce"].includes(preferences.reducedMotion)) {
                    reducedMotion = preferences.reducedMotion;
                }
            } else {
                console.warn("Stored player preferences are unsupported; using defaults.");
            }

            // Match the v1 store's case-insensitive fields and whole-record fallback for malformed types.
            if (preferences && typeof preferences === "object" && !Array.isArray(preferences)) {
                const fields = readLayoutFields(value);
                if (fields && Number(fields.version) === 1 && ["system", "light", "dark"].includes(fields.theme)) {
                    readingWidth = fields.readingwidth;
                    lineSpacing = fields.linespacing;
                }
            }
        }
    } catch (error) {
        console.warn("Could not read stored player preferences; using defaults.", error);
    }
    document.documentElement.dataset.twTheme = theme;
    document.documentElement.dataset.twTextSize = String(textSizePercent);
    document.documentElement.dataset.twHideMechanicalNotes = String(hideMechanicalNotes);
    applyReadingLayout("readingWidth", readingWidth);
    applyReadingLayout("lineSpacing", lineSpacing);
    document.documentElement.dataset.twReducedMotion = reducedMotion;
    document.documentElement.style.setProperty("--tw-base-font-size", `${18 * textSizePercent / 100}px`);
})();
