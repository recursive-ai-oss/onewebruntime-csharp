import type { Component } from "svelte";

/** What the Counter component takes. */
export interface CounterProps {
  /** The text before the value. */
  label?: string;
  /** The value the counter starts at; a new value resets it. */
  start?: number;
  /** How much one click adds. */
  step?: number;
  /** Called with the new value after every click. */
  onchange?: (value: number) => void;
}

/** A counter with an increment button. */
export const Counter: Component<CounterProps>;

/** Creates props for a Counter that stay reactive: assign to the returned object to change the mounted component. */
export function createCounterProps(initial?: CounterProps): CounterProps;
