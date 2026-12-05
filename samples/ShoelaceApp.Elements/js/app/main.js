// The page's entry module: defines the Shoelace elements and the Web Awesome elements the page uses. Bare specifiers resolve through the import map the build wrote.
import { setBasePath } from "@shoelace-style/shoelace";

// Shoelace's default icon library fetches <base>/assets/icons/<name>.svg through the page's resolver; the build embedded the few icons used.
setBasePath("/_npm/@shoelace-style/shoelace@2.20.1/dist");

// Each library's theme is a plain style sheet of custom properties, linked like any page links one; the window reads it through the resolver.
for (const href of ["/_npm/@shoelace-style/shoelace@2.20.1/dist/themes/light.css", "/_npm/@awesome.me/webawesome@3.15.0/dist/styles/webawesome.css"]) {
  const link = document.createElement("link");
  link.rel = "stylesheet";
  link.href = href;
  document.head.append(link);
}

// Web Awesome's package entry is a loader that discovers tags and fetches components on demand; the page defines the ones it uses directly.
const wa = "@awesome.me/webawesome/dist/components/";
await Promise.all(["input/input", "select/select", "option/option", "checkbox/checkbox", "switch/switch", "radio-group/radio-group", "radio/radio",
  "textarea/textarea", "slider/slider", "button/button", "tab-group/tab-group", "tab/tab", "tab-panel/tab-panel", "details/details", "callout/callout"]
  .map((name) => import(wa + name + ".js")));

window.__shoelaceReady = true;
