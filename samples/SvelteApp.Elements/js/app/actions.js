// Svelte actions: functions called with an element when it is mounted, returning { destroy } for when it leaves.

/** Sets the element's title and tells the page. */
export function tooltip(node, text) {
  node.title = text;
  node.dataset.tooltip = "on";
  return {
    update(next) { node.title = next; },
    destroy() { node.dataset.tooltip = "off"; },
  };
}

/** Reports the element's content box size to a callback, through a ResizeObserver. */
export function size(node, report) {
  const ro = new ResizeObserver((entries) => {
    const r = entries[0].contentRect;
    report(Math.round(r.width) + "x" + Math.round(r.height));
  });
  ro.observe(node);
  return { destroy() { ro.disconnect(); } };
}
