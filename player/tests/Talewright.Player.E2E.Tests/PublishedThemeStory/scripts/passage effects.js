import { message } from "./shared/message.js";

export function mount(api, { mountPoint }) {
    mountPoint.textContent = message;
    mountPoint.dataset.moduleUrl = import.meta.url;
}
