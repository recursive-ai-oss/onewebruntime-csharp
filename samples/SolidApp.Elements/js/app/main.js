// The page's entry module: renders the application into #root. window.__dispose lets the page's own scripts and C# stop it.
import { render } from "@solidjs/web";
import { App } from "./app.js";
import "./components.js";
import sheet from "./app.css" with { type: "css" };

document.adoptedStyleSheets = [...document.adoptedStyleSheets, sheet];
const events = [];
window.__events = events;
window.__dispose = render(() => App({ onEvent: (message) => events.push(message) }), document.getElementById("root"));
window.__solidReady = true;
