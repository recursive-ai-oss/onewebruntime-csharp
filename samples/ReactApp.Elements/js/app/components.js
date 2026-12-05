// Components the C# side renders itself: a counter whose label, start value and change callback come from props.
import { createElement as h, useState, useEffect } from "react";

/** A counter with a button; calls props.onChange(value) after every change. */
export function Counter({ label = "Count", start = 0, step = 1, onChange }) {
  const [value, setValue] = useState(start);
  // A new start from the parent resets the counter (the prop changed, not the state).
  useEffect(() => { setValue(start); }, [start]);
  return h("div", { className: "counter", id: "counter" },
    h("span", { className: "counter-label" }, label),
    h("output", { className: "counter-value", id: "counter-value" }, String(value)),
    h("button", {
      type: "button", id: "counter-inc",
      onClick: () => {
        const next = value + step;
        setValue(next);
        if (onChange) onChange(next);
      },
    }, "+" + step));
}
