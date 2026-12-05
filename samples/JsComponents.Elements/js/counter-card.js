// A small Lit component: a card with a heading, a count, two buttons and two slots.
// Its declarations (owr/types/owr-cards@1.0.0) describe it to the proxy generator.
import { LitElement, html, css } from "lit";

export class OwrCounterCard extends LitElement {
  static properties = {
    heading: { type: String },
    count: { type: Number, reflect: true },
    step: { type: Number },
    theme: { type: String, reflect: true },
  };

  static styles = css`
    :host { display: block; }
    .card { box-sizing: border-box; padding: 12px 16px; border: 1px solid #d4d4d8; border-radius: 10px; background: #ffffff; color: #09090b; }
    .card.dark { background: #18181b; color: #fafafa; border-color: #3f3f46; }
    header { font-weight: 600; margin-bottom: 8px; }
    .row { display: flex; align-items: center; gap: 8px; margin-bottom: 8px; }
    .value { min-width: 36px; font-size: 22px; font-weight: 700; }
    button { height: 28px; padding: 0 12px; border: 0; border-radius: 6px; background: #4f46e5; color: #ffffff; font-size: 13px; }
  `;

  constructor() {
    super();
    this.heading = "Counter";
    this.count = 0;
    this.step = 1;
    this.theme = "light";
  }

  /** Adds `by` (default `step`) to the count and returns the new count. */
  increment(by = this.step) {
    const previous = this.count;
    this.count = previous + by;
    this.dispatchEvent(new CustomEvent("count-change", { detail: { previous, current: this.count }, bubbles: true, composed: true }));
    return this.count;
  }

  reset() {
    const previous = this.count;
    this.count = 0;
    this.dispatchEvent(new CustomEvent("count-change", { detail: { previous, current: 0 }, bubbles: true, composed: true }));
  }

  render() {
    return html`<div class="card ${this.theme}" part="card">
      <header><slot name="title">${this.heading}</slot></header>
      <div class="row">
        <span class="value" part="value">${this.count}</span>
        <button id="inc" @click=${() => this.increment()}>+${this.step}</button>
        <button id="reset" @click=${() => this.reset()}>Reset</button>
      </div>
      <slot></slot>
    </div>`;
  }
}

customElements.define("owr-counter-card", OwrCounterCard);
