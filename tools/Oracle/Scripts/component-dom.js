// Writes what markup cannot carry back into the page, then returns the page as markup with declarative shadow roots (HTML 13.3).
(() => {
  let sheets = 0;
  const flat = (root, into) => {
    const list = root.adoptedStyleSheets;
    if (!list || !list.length) return;
    const st = document.createElement("style");
    st.setAttribute("data-adopted", "");
    st.textContent = [...list].map((s) => window.__sheetText.has(s) ? window.__sheetText.get(s) : [...s.cssRules].map((r) => r.cssText).join("\n")).join("\n");
    into.append(st);
    sheets++;
  };
  flat(document, document.head);
  for (const r of window.__roots) flat(r, r);
  for (const root of [document, ...window.__roots]) {
    for (const el of root.querySelectorAll("input, textarea, option")) {
      if (el.localName === "input") {
        if (["checkbox", "radio"].includes(el.type)) el.toggleAttribute("checked", el.checked);
        else if (el.type !== "file") el.setAttribute("value", el.value);
      } else if (el.localName === "textarea") el.textContent = el.value;
      else el.toggleAttribute("selected", el.selected);
    }
  }
  const aria = ["ariaAtomic", "ariaAutoComplete", "ariaBusy", "ariaChecked", "ariaColCount", "ariaColIndex", "ariaColSpan", "ariaCurrent",
    "ariaDescription", "ariaDisabled", "ariaExpanded", "ariaHasPopup", "ariaHidden", "ariaInvalid", "ariaKeyShortcuts", "ariaLabel",
    "ariaLevel", "ariaLive", "ariaModal", "ariaMultiLine", "ariaMultiSelectable", "ariaOrientation", "ariaPlaceholder", "ariaPosInSet",
    "ariaPressed", "ariaReadOnly", "ariaRelevant", "ariaRequired", "ariaRoleDescription", "ariaRowCount", "ariaRowIndex", "ariaRowSpan",
    "ariaSelected", "ariaSetSize", "ariaSort", "ariaValueMax", "ariaValueMin", "ariaValueNow", "ariaValueText"];
  for (const [el, internals] of window.__internals) {
    if (internals.role && !el.hasAttribute("role")) el.setAttribute("role", internals.role);
    for (const p of aria) {
      const attr = "aria-" + p.slice(4).toLowerCase();
      if (internals[p] != null && !el.hasAttribute(attr)) el.setAttribute(attr, internals[p]);
    }
  }
  const el = document.documentElement;
  const shell = el.cloneNode(false).outerHTML;
  const close = "</" + el.localName + ">";
  const html = shell.slice(0, shell.length - close.length) + el.getHTML({ serializableShadowRoots: true }) + close;
  const doctype = document.doctype ? new XMLSerializer().serializeToString(document.doctype) : null;
  return JSON.stringify({ html, doctype, sheets });
})()
