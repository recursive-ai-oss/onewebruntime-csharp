import { LitElement } from 'lit';

export type CounterTheme = 'light' | 'dark';

export interface CounterChangeDetail {
    previous: number;
    current: number;
}

/** Options that tune how a counter steps. */
export interface CounterOptions {
    step?: number;
    wrap?: boolean;
    labels?: string[];
}

/**
 * A counter with a label and an increment button.
 *
 * @event counter-change - Fired when the value changes.
 * @slot - The label content.
 * @slot icon - An icon shown before the label.
 * @csspart value - The element showing the value.
 * @cssprop --counter-color - The value's colour.
 */
export declare class OwrCounter extends LitElement {
    /** The current value. */
    count: number;
    /** The text shown beside the value. */
    label: string;
    /** The colour theme. */
    theme: CounterTheme;
    /** The largest value, when there is one. */
    max?: number;
    readonly isAtMax: boolean;
    /** Adds `by` (default 1) to the value and returns the new value. */
    increment(by?: number): number;
    /** Applies options in one call. */
    configure(options: CounterOptions): void;
    /** Resets to zero after the next update. */
    reset(): Promise<void>;
    /** Looks up a formatted value. */
    format(value: number | string, locale?: string): string;
    on(listener: (event: CustomEvent<CounterChangeDetail>) => void): () => void;
    private internalState;
}

export declare function createCounter(label: string, options?: CounterOptions): OwrCounter;

declare global {
    interface HTMLElementTagNameMap {
        'owr-counter': OwrCounter;
    }
    interface HTMLElementEventMap {
        'counter-change': CustomEvent<CounterChangeDetail>;
    }
}
