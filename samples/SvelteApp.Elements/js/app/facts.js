// What a trace reads from the page: the state a user can see, in one plain object. The C# tour builds the same object from the DOM.
window.__facts = () => {
  const q = (s) => document.querySelector(s);
  const all = (s) => [...document.querySelectorAll(s)];
  const text = (s) => { const e = q(s); return e ? e.textContent : null; };
  const ce = q("owr-svelte-counter");
  return {
    todos: all("#todo-list li").map((li) => ({
      id: li.getAttribute("data-id"),
      text: li.querySelector(".text") ? li.querySelector(".text").textContent : li.textContent,
      done: li.classList.contains("done"),
      checked: li.querySelector("input") ? li.querySelector("input").checked : null,
      tip: (li.querySelector(".remove") || {}).title || null,
      tipState: li.querySelector(".remove") ? li.querySelector(".remove").dataset.tooltip : null,
    })),
    count: text("#todo-count"),
    filters: all(".filters button").map((b) => b.id + ":" + b.getAttribute("aria-pressed")),
    input: { value: q("#todo-text").value, focused: document.activeElement ? document.activeElement.id : null },
    form: {
      name: q("#f-name").value, role: q("#f-role").value, agree: q("#f-agree").checked, bio: q("#f-bio").value,
      level: all("#signup input[type=radio]").filter((r) => r.checked).map((r) => r.value),
      roleShown: q("#f-role").selectedOptions[0].textContent, agreeShown: q("#f-agree").matches(":checked"), roleOptionSelected: q("#f-role option:checked").value,
      errors: all("#signup .error").map((e) => e.textContent), result: text("#signup-result"),
    },
    panel: { present: !!q("#fade-panel"), title: text("#card-title"), body: text("#card-body"), button: text("#panel-toggle") },
    lookup: { pending: text("#lookup-pending"), result: text("#lookup-result"), error: text("#lookup-error") },
    boundary: { fallback: text("#boundary-fallback"), calm: text("#bomb") },
    measure: text("#measure-size"),
    pad: text("#pad"),
    theme: { button: text("#theme-toggle"), app: q("#app").className.split(" ").filter((c) => !c.startsWith("svelte-")).join(" "), tools: q("#tools").getAttribute("data-theme") },
    element: ce ? { label: ce.shadowRoot.querySelector(".label").textContent, count: ce.shadowRoot.querySelector("output").textContent, attr: ce.getAttribute("count"), prop: ce.count } : null,
    log: all("#event-log li").map((li) => li.textContent),
    events: (window.__events || []).slice(),
    active: document.activeElement ? document.activeElement.id : null,
  };
};
