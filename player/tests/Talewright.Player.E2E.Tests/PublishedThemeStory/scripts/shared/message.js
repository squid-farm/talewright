export const message = "Published relative import worked.";

export function mount(api, { mountPoint }) {
    mountPoint.dataset.moduleUrl = import.meta.url;
}
