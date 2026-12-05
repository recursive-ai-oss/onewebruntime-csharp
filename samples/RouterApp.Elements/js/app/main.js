// The page's entry module: renders the router into #root. window.__router lets the page's own scripts reach it.
import { createElement as h, StrictMode } from "react";
import { createRoot } from "react-dom/client";
import { RouterProvider } from "react-router";
import { router } from "./router.js";
import sheet from "./app.css" with { type: "css" };

document.adoptedStyleSheets = [...document.adoptedStyleSheets, sheet];
window.__router = router;
const root = createRoot(document.getElementById("root"));
root.render(h(RouterProvider, { router }));
window.__reactRoot = root;
window.__routerReady = true;
