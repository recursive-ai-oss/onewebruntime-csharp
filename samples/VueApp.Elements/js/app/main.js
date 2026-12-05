// The page's entry module. The page says which build of Vue it wants (`window.__vueBuild`): the development build, which is also what the typed
// proxies reach through the package name, or the production build that skips the warnings and the checks.
import { mountApp } from "/app/app.js";

const Vue = await import(window.__vueBuild === "production" ? "vue/dist/vue.esm-browser.prod.js" : "vue");
window.__events = [];
window.__vue = Vue;
window.__vueApp = mountApp(Vue, window.__events);
window.__vueReady = true;
