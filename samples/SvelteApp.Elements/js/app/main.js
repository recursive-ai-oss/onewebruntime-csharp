// The page's entry module: mounts the application into #root. window.__events collects what the page reports; the C# side and the Chrome trace read it.
import { mount } from "svelte";
import App from "./App.svelte";
import "./CounterElement.svelte";

const events = [];
window.__events = events;
// The custom element's own events, seen by a listener on the document like any page script would.
document.addEventListener("count-change", (e) => events.push("count-change:" + e.detail));
window.__app = mount(App, { target: document.getElementById("root"), props: { onEvent: (message) => events.push(message) } });
window.__svelteReady = true;
