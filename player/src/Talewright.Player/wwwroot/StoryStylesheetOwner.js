export { createUrl } from "./Components/MediaView.razor.js";

function storyLinks(ownerId) {
    return Array.from(document.querySelectorAll("link[data-tw-story-style]"))
        .filter(link => link.dataset.twStoryStyleOwner === ownerId);
}

function playerStylesheet() {
    return Array.from(document.querySelectorAll('link[rel="stylesheet"]'))
        .find(link => new URL(link.href, document.baseURI).pathname.endsWith("/_content/Talewright.Player/talewright.css"));
}

export function createStylesheet(css) {
    return URL.createObjectURL(new Blob([css], { type: "text/css;charset=utf-8" }));
}

export function revokeStylesheets(urls) {
    urls.forEach(url => URL.revokeObjectURL(url));
}

export async function replace(ownerId, urls) {
    const base = playerStylesheet();
    if (!base) throw new Error("The Talewright player stylesheet is unavailable.");
    storyLinks(ownerId).forEach(link => link.remove());

    const links = [];
    let previous = base;
    for (const url of urls) {
        const link = document.createElement("link");
        link.rel = "stylesheet";
        link.dataset.twStoryStyle = "";
        link.dataset.twStoryStyleOwner = ownerId;
        const loaded = new Promise(resolve => {
            link.addEventListener("load", () => resolve(true), { once: true });
            link.addEventListener("error", () => resolve(false), { once: true });
        });
        link.href = url;
        previous.after(link);
        previous = link;
        links.push({ link, loaded });
    }

    const results = await Promise.all(links.map(entry => entry.loaded));
    const failed = [];
    for (let index = 0; index < results.length; ++index) {
        if (results[index]) continue;
        links[index].link.remove();
        failed.push(index);
    }
    return failed;
}

export function clear(ownerId) {
    storyLinks(ownerId).forEach(link => link.remove());
}
