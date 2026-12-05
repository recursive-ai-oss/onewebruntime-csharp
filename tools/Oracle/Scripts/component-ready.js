// After the page loaded: lets every component finish rendering, then merges adjacent text nodes (markup reads them back as one).
(async () => {
  for (let round = 0; round < 4; round++) {
    const els = [];
    const walk = (root) => { for (const el of root.querySelectorAll("*")) { els.push(el); if (el.shadowRoot) walk(el.shadowRoot); } };
    walk(document);
    for (const r of window.__roots) for (const el of r.querySelectorAll("*")) els.push(el);
    await Promise.all(els.map((el) => (el.updateComplete ? el.updateComplete.catch(() => 0) : 0)));
    await new Promise((r) => setTimeout(r, 400));
  }
  await document.fonts.ready;
  await new Promise((r) => setTimeout(r, 1500));
  document.normalize();
  for (const r of window.__roots) r.normalize();
  return JSON.stringify({ roots: window.__roots.length, undefined: [...document.querySelectorAll(":not(:defined)")].map((e) => e.localName) });
})()
