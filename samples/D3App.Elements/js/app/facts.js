// What a trace reads from the page: the attributes, boxes and tick text a user sees, in one plain object. The C# tour builds the same object
// by running this script; Chrome runs it in the page.
window.__facts = () => {
  const all = (s) => [...document.querySelectorAll(s)];
  const r2 = (n) => Math.round(n * 100) / 100;
  const box = (e) => { if (!e) { return null; } const b = e.getBBox(); return [r2(b.x), r2(b.y), r2(b.width), r2(b.height)]; };
  const ticks = (s) => all(s + " .tick").map((t) => ({ text: t.textContent, transform: t.getAttribute("transform") }));
  const q = (s) => document.querySelector(s);
  const zoomed = window.__zoom ? window.__zoom.transform() : null;
  return {
    stamp: q("#stamp").textContent,
    bars: all("#bar-chart rect.bar").map((b) => ({ x: b.getAttribute("x"), y: b.getAttribute("y"), width: b.getAttribute("width"), height: b.getAttribute("height"), hot: b.classList.contains("hot") })),
    barXTicks: ticks("#bar-chart .x-axis"),
    barYTicks: ticks("#bar-chart .y-axis"),
    tip: q("#tip").textContent,
    lineD: q("#zoom-chart path.line").getAttribute("d").slice(0, 120),
    lineXTicks: ticks("#zoom-chart .x-axis"),
    zoomLabel: q("#zoom-label").textContent,
    zoom: zoomed ? { k: r2(zoomed.k), x: r2(zoomed.x), y: r2(zoomed.y) } : null,
    zoomEvents: window.__zoom ? window.__zoom.events() : [],
    ticks: window.__ticks,
    csharp: q("#csharp-root") ? q("#csharp-root").innerHTML.length > 0 : false,
    // Boxes from getBBox, in each element's own user space (the text ones depend on the fonts and are compared with a tolerance).
    metrics: {
      bars: box(q("#bar-chart .bars")),
      barDomain: box(q("#bar-chart .x-axis .domain")),
      line: box(q("#zoom-chart path.line")),
      clip: box(q("#plot-clip rect")),
      tip: box(q("#tip")),
      zoomLabel: box(q("#zoom-label")),
      tickText: all("#bar-chart .x-axis .tick text").map((t) => r2(t.getComputedTextLength())),
    },
  };
};
