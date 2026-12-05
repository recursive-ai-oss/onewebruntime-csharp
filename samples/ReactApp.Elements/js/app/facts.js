// What a trace reads from the page: the state a user can see, in one plain object. The C# tour builds the same object from the DOM.
window.__facts = () => {
  const q = (s) => document.querySelector(s);
  const all = (s) => [...document.querySelectorAll(s)];
  const text = (s) => { const e = q(s); return e ? e.textContent : null; };
  return {
    todos: all("#todo-list li").map((li) => ({
      id: li.getAttribute("data-id"),
      text: li.querySelector(".text") ? li.querySelector(".text").textContent : li.textContent,
      done: li.classList.contains("done"),
      checked: li.querySelector("input") ? li.querySelector("input").checked : null,
    })),
    count: text("#todo-count"),
    filters: all(".filters button").map((b) => b.id + ":" + b.getAttribute("aria-pressed")),
    input: { value: q("#todo-text").value, focused: document.activeElement ? document.activeElement.id : null },
    form: {
      name: q("#f-name").value, role: q("#f-role").value, agree: q("#f-agree").checked, bio: q("#f-bio").value,
      // What the controls show, as selectors and the selected option see it (the checked and selected states the page draws).
      roleShown: q("#f-role").selectedOptions[0].textContent, agreeShown: q("#f-agree").matches(":checked"), roleOptionSelected: q("#f-role option:checked").value,
      errors: all("#signup .error").map((e) => e.textContent), result: text("#signup-result"),
    },
    portal: { modal: text("#portal-root #modal p"), inRoot: !!q("#root #modal"), button: text("#portal-toggle") },
    lazy: { panel: text("#lazy-panel h3"), fallback: !!q("#lazy-fallback"), button: text("#lazy-toggle") },
    boundary: { fallback: text("#boundary-fallback"), calm: text("#bomb") },
    measure: text("#measure-size"),
    pad: text("#pad"),
    theme: { button: text("#theme-toggle"), app: q("#app").className, tools: q("#tools").getAttribute("data-theme") },
    log: all("#event-log li").map((li) => li.textContent),
    events: (window.__events || []).slice(),
    active: document.activeElement ? document.activeElement.id : null,
  };
};
