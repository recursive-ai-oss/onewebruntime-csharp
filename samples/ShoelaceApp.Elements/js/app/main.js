// The page's entry module: defines the Shoelace elements and the Web Awesome elements the page uses. Bare specifiers resolve through the import map the build wrote.
import { setBasePath } from "@shoelace-style/shoelace";

// Shoelace's default icon library fetches <base>/assets/icons/<name>.svg through the page's resolver; the build embedded the few icons used.
setBasePath("/_npm/@shoelace-style/shoelace@2.20.1/dist");

// Workaround: the window's page has no stylesheet resolver for <link rel=stylesheet>; remove this step when it has one.
// Each library's theme is a plain style sheet of custom properties. A OneApp window paints the document's <style> elements and adopted sheets
// but has no way to fetch a <link>ed sheet, so the page fetches the text through the resolver (following @import) and puts it in a <style>.
async function sheetText(url) {
  const text = await (await fetch(url)).text();
  const imports = [...text.matchAll(/@import\s+url\(['"]?([^'")]+)['"]?\)\s*;/g)];
  let out = text;
  for (const m of imports) {
    out = out.replace(m[0], await sheetText(new URL(m[1], new URL(url, location.href)).href));
  }
  return out;
}
for (const href of ["/_npm/@shoelace-style/shoelace@2.20.1/dist/themes/light.css", "/_npm/@awesome.me/webawesome@3.15.0/dist/styles/webawesome.css"]) {
  const style = document.createElement("style");
  style.textContent = await sheetText(href);
  document.head.append(style);
}

// Web Awesome's package entry is a loader that discovers tags and fetches components on demand; the page defines the ones it uses directly.
const wa = "@awesome.me/webawesome/dist/components/";
await Promise.all(["input/input", "select/select", "option/option", "checkbox/checkbox", "switch/switch", "radio-group/radio-group", "radio/radio",
  "textarea/textarea", "slider/slider", "button/button", "tab-group/tab-group", "tab/tab", "tab-panel/tab-panel", "details/details", "callout/callout"]
  .map((name) => import(wa + name + ".js")));

window.__shoelaceReady = true;
