// What a trace reads from the page: the state a user can see, in one plain object. The C# tour builds the same object from the DOM.
window.__facts = () => {
  const q = (s) => document.querySelector(s);
  const all = (s) => [...document.querySelectorAll(s)];
  const text = (s) => { const e = q(s); return e ? e.textContent : null; };
  const style = (s, p) => { const e = q(s); return e ? getComputedStyle(e)[p] : null; };
  return {
    heading: text("h1"),
    form: {
      name: q("#name").value, agree: q("#agree").checked, color: q("#color").value,
      tags: all("#tags option").filter((o) => o.selected).map((o) => o.value),
      size: all("input[type=radio]").filter((r) => r.checked).map((r) => r.value),
      notes: q("#notes").value, age: q("#age").value,
      summary: text("#summary"), submitted: text("#submitted"), effect: text("#effect"), notesLength: text("#notes-length"),
      tint: q("#name").dataset.tint,
    },
    list: {
      rows: all("#items li").map((li) => ({ text: li.textContent, cls: li.className, uid: li.dataset.uid || null, tint: li.dataset.tint || null })),
      total: text("#total"), fetched: text("#fetched"),
      filter: q("#filter").value, newLabel: q("#new-label").value,
    },
    toggles: {
      vShow: style("#v-show", "display"), vIf: !!q("#v-if"), vElse: !!q("#v-else"),
      inPortal: text("#portal #in-portal"), inApp: !!q("#app #in-portal"),
      fader: q("#fader") ? q("#fader").className : null,
      tab: text(".tab"), tabCounter: text(".tab-inc"), tabs: all(".tab").length,
      suspense: { fallback: text("#fallback"), remote: text("#remote") },
    },
    context: {
      badge: text("#badge"), badgeTheme: q("#badge").getAttribute("data-theme"),
      stepper: text("#stepper-log"),
      boundary: { error: text("#boundary-error"), calm: text("#bomb") },
      strict: text("#strict"),
    },
    events: { clicks: text("#clicks"), order: text("#order-log"), link: q("#link").getAttribute("href") },
    log: (window.__events || []).slice(),
    active: document.activeElement ? document.activeElement.id : null,
  };
};
