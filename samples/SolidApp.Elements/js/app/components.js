// Components the C# side renders itself: a counter whose label, start value and change callback come from props, and a readout of a signal
// C# owns.
import { createSignal } from "solid-js";
import html from "@solidjs/html";

/** A counter with a button; calls props.onChange(value) after every change. A new props.start resets it: the signal is derived from the prop and writable. */
export function Counter(props) {
  const [value, setValue] = createSignal(() => props.start ?? 0);
  const step = () => props.step ?? 1;
  return html`<div class="counter" id="counter"><span class="counter-label">${() => props.label ?? "Count"}</span><output class="counter-value" id="counter-value">${value}</output><button type="button" id="counter-inc" onClick=${(e) => {
    const next = value() + step();
    setValue(next);
    if (props.onChange) props.onChange(next);
  }}>${() => "+" + step()}</button></div>`;
}

/** Shows props.source(), an accessor the caller owns; it follows the signal behind it. */
export function Readout(props) {
  return html`<output id="readout">${() => props.source()}</output>`;
}
