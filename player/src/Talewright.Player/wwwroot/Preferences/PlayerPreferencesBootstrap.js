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
                // The store discards the whole record when a known field has the wrong JSON type.
                const optional = (value, isValid) => value == null || isValid(value);
                const isString = value => typeof value === "string";
                if (optional(preferences.textSizePercent, value => (value | 0) === value)
                    && optional(preferences.hideMechanicalNotes, value => typeof value === "boolean")
                    && optional(preferences.reducedMotion, isString)
                    && optional(preferences.readingWidth, isString)
                    && optional(preferences.lineSpacing, isString)) {
                    readingWidth = preferences.readingWidth;
                    lineSpacing = preferences.lineSpacing;
                }
            } else {
                console.warn("Stored player preferences are unsupported; using defaults.");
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
