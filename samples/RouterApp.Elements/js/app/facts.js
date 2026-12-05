// window.__facts(): what a user sees of the page and what the history holds, as one plain object. The Chrome trace and the C# tour both read it.
// history.length counts the entries before the page too (the driver's tab starts with one), so it is reported from the page's own first entry.
const historyBase = history.length - 1;
window.__facts = function () {
  const q = (s) => document.querySelector(s);
  const all = (s) => Array.from(document.querySelectorAll(s));
  const text = (s) => (q(s) ? q(s).textContent : null);
  const state = history.state;
  return {
    loc: location.pathname + location.search + location.hash,
    historyLength: history.length - historyBase,
    // The shape of history.state, not the router's random key.
    historyState: state === null ? null : { keys: Object.keys(state).sort(), idx: state.idx, usr: state.usr === undefined ? null : state.usr, keyType: typeof state.key },
    title: document.title,
    navigation: text("#nav-state"),
    routerNavigation: window.__router ? window.__router.state.navigation.state : null,
    nav: all("#nav a").map((a) => a.textContent + ":" + a.className + ":" + a.getAttribute("aria-current")),
    view: all("#view h2, #view h3").map((e) => e.textContent),
    text: text("#view"),
    users: all("#user-list a").map((a) => a.textContent + ":" + a.className + ":" + a.getAttribute("href")),
    user: { name: text("#user h3"), param: text("#user .param"), error: text("#user-error") },
    form: { name: q("#u-name") ? q("#u-name").value : null, role: q("#u-role") ? q("#u-role").value : null, error: text("#u-error"), save: text("#u-save") },
    search: { input: q("#q") ? q("#q").value : null, state: text("#search-state"), found: all("#found li").map((li) => li.textContent) },
    error: text("#error .message"),
    scrollY: Math.round(window.scrollY),
    active: document.activeElement ? document.activeElement.id : null,
  };
};
