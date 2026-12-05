// What a trace reads from the page: the state a user can see, in one plain object. The C# tour builds the same object from the DOM.
window.__facts = () => {
  const q = (s) => document.querySelector(s);
  const all = (s) => [...document.querySelectorAll(s)];
  const text = (s) => { const e = q(s); return e ? e.textContent : null; };
  return {
    todos: all("#todo-list li").map((li) => ({
      id: li.getAttribute("data-id"),
      text: li.querySelector(".text").textContent,
      done: li.classList.contains("done"),
      checked: li.querySelector("input").checked,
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
    tab: { view: text("#tab-view"), tags: all("#tag-list li").map((li) => li.textContent) },
    remote: { items: all("#remote-list li").map((li) => li.textContent), fallback: !!q("#remote-fallback"), page: text("#remote-page") },
    portal: { modal: text("#portal-root #modal p"), inRoot: !!q("#root #modal"), button: text("#portal-toggle") },
    boundary: { fallback: text("#boundary-fallback"), calm: text("#bomb") },
    pad: text("#pad"),
    theme: { button: text("#theme-toggle"), app: q("#app").className, tools: q("#tools").getAttribute("data-theme") },
    log: all("#event-log li").map((li) => li.textContent),
    events: (window.__events || []).slice(),
    active: document.activeElement ? document.activeElement.id : null,
  };
};
