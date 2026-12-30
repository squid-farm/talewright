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
                // JSON.parse loses number spelling. Mark decimal/exponent tokens as invalid types
                // for layout validation only, without changing quoted strings or other preferences.
                const layoutJson = value.replace(/"(?:[^"\\]|\\.)*"|-?(?:0|[1-9][0-9]*)(?:\.[0-9]+(?:[eE][+-]?[0-9]+)?|[eE][+-]?[0-9]+)/g,
                    token => token.startsWith('"') ? token : "{}");
                const layoutPreferences = layoutJson === value ? preferences : JSON.parse(layoutJson);
                const fields = Object.fromEntries(Object.entries(layoutPreferences).map(([key, value]) => [key.toLowerCase(), value]));
                const isInt32 = value => {
                    const number = typeof value === "string" && /^[+-]?[0-9]+$/.test(value) ? Number(value) : value;
                    return Number.isInteger(number) && number >= -2147483648 && number <= 2147483647;
                };
                const isOptionalString = value => value == null || typeof value === "string";
                if (isInt32(fields.version) && Number(fields.version) === 1
                    && ["system", "light", "dark"].includes(fields.theme)
                    && (fields.textsizepercent == null || isInt32(fields.textsizepercent))
                    && (fields.hidemechanicalnotes == null || typeof fields.hidemechanicalnotes === "boolean")
                    && isOptionalString(fields.readingwidth) && isOptionalString(fields.linespacing)
                    && isOptionalString(fields.reducedmotion)) {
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
