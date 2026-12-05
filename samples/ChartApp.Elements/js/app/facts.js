// What a trace reads from the page: Chart.js's own state and a few canvas pixels, in one plain object. The C# tour reads the same object.
window.__facts = () => {
  const hex = (d) => "#" + [d[0], d[1], d[2]].map((v) => v.toString(16).padStart(2, "0")).join("") + (d[3] === 255 ? "" : "/" + d[3]);
  const px = (c, x, y) => hex(c.ctx.getImageData(Math.round(x), Math.round(y), 1, 1).data);
  const r = (n) => Math.round(n * 100) / 100;
  const out = { charts: {}, ticks: window.__ticks(), updates: { ...window.__updates }, events: window.__events.slice() };
  for (const [id, c] of Object.entries(window.__charts)) {
    const a = c.chartArea;
    const scales = {};
    for (const [sid, s] of Object.entries(c.scales)) scales[sid] = { min: r(s.min), max: r(s.max) };
    const meta = c.getDatasetMeta(0);
    // A pixel inside solid colour, never on an antialiased edge: the centre of the first three bars or slices, and for the line and scatter charts the
    // middle of each legend box (a filled rectangle in the dataset's colour).
    const solid = c.config.type === "bar" || c.config.type === "doughnut";
    const probes = solid
      ? meta.data.slice(0, 3).map((e) => {
        const p = e.getCenterPoint();
        return { x: Math.round(p.x), y: Math.round(p.y), pixel: meta.hidden ? null : px(c, p.x, p.y) };
      })
      : c.legend.legendHitBoxes.map((h) => ({ x: Math.round(h.left + 20), y: Math.round(h.top + h.height / 2), pixel: px(c, h.left + 20, h.top + h.height / 2) }));
    const t = c.tooltip;
    out.charts[id] = {
      canvas: [c.canvas.width, c.canvas.height],
      size: [c.width, c.height],
      style: [c.canvas.style.width, c.canvas.style.height],
      area: [a.left, a.top, a.right, a.bottom].map(Math.round),
      scales,
      visible: c.data.datasets.map((_d, i) => c.isDatasetVisible(i)),
      sliceVisible: id === "doughnut" ? c.data.labels.map((_l, i) => c.getDataVisibility(i)) : undefined,
      data: c.data.datasets.map((d) => d.data.map((v) => (typeof v === "object" ? [v.x, v.y] : v))),
      active: c.getActiveElements().map((e) => [e.datasetIndex, e.index]),
      tooltip: { title: t.title ?? null, body: (t.body ?? []).map((b) => b.lines), active: t.getActiveElements().map((e) => [e.datasetIndex, e.index]), shown: t.opacity > 0.99 },
      probes,
      badge: id === "line" ? px(c, a.right - 5, a.top + 5) : undefined,
    };
  }
  return out;
};

// Where things are in viewport CSS pixels, for writing the steps of a trace: each canvas, its legend items and the points of its first dataset.
window.__geometry = () => {
  const out = {};
  for (const [id, c] of Object.entries(window.__charts)) {
    const r = c.canvas.getBoundingClientRect();
    const boxes = c.legend ? c.legend.legendHitBoxes : [];
    const items = (c.legend ? c.legend.legendItems : []).map((i, n) => ({ text: i.text, hidden: i.hidden, x: Math.round(r.left + boxes[n].left), y: Math.round(r.top + boxes[n].top), w: Math.round(boxes[n].width), h: Math.round(boxes[n].height) }));
    const points = c.getDatasetMeta(0).data.map((e) => { const p = e.getCenterPoint ? e.getCenterPoint() : e; return [Math.round(r.left + p.x), Math.round(r.top + p.y)]; });
    out[id] = { canvas: [r.left, r.top, r.width, r.height].map(Math.round), legend: items, points };
  }
  return out;
};
