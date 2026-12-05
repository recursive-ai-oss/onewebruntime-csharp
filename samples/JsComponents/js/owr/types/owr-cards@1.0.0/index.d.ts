import { LitElement } from 'lit';

export type CounterTheme = 'light' | 'dark';

/** What a `count-change` event carries. */
export interface CountChange {
    previous: number;
    current: number;
}

/**
 * A card with a title, a counter and two buttons.
 *
 * @event count-change - Fired after the count changed; `detail` has the old and new value.
 * @slot - The card's body.
 * @slot title - The heading; the `heading` property is shown when the slot is empty.
 * @csspart card - The card's box.
 * @csspart value - The element showing the count.
 */
export declare class OwrCounterCard extends LitElement {
    /** The heading shown when no `title` slot content is given. */
    heading: string;
    /** The current count. */
    count: number;
    /** How much a click on the increment button adds. */
    step: number;
    /** The colour theme. */
    theme: CounterTheme;
    /** Adds `by` (default `step`) to the count and returns the new count. */
    increment(by?: number): number;
    /** Sets the count to zero. */
    reset(): void;
}

declare global {
    interface HTMLElementTagNameMap {
        'owr-counter-card': OwrCounterCard;
    }
    interface HTMLElementEventMap {
        'count-change': CustomEvent<CountChange>;
    }
}
