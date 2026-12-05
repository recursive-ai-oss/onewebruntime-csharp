// The page's entry module: renders the application into #root. window.__root lets the page's own scripts and C# reach the root.
import { createElement as h, StrictMode } from "react";
import { createRoot } from "react-dom/client";
import { App } from "./app.js";
import "./components.js";
import sheet from "./app.css" with { type: "css" };

document.adoptedStyleSheets = [...document.adoptedStyleSheets, sheet];
const events = [];
window.__events = events;
const root = createRoot(document.getElementById("root"));
root.render(h(App, { onEvent: message => events.push(message) }));
window.__reactRoot = root;
window.__reactReady = true;
