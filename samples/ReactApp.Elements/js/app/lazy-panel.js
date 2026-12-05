// Loaded on demand through React.lazy: a default export that is a component.
import { createElement as h } from "react";

export default function LazyPanel({ title }) {
  return h("section", { id: "lazy-panel", className: "panel" }, h("h3", null, title), h("p", null, "Loaded on demand."));
}
