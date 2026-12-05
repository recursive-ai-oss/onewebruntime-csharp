import { Component, Ref } from "vue";

/** What the counter component takes. */
export interface CounterProps {
  /** The text before the value. */
  label?: string;
  /** The value the counter starts at. */
  start?: number;
  /** How much one click adds. */
  step?: number;
  /** A shared count: the component shows it and writes to it. */
  model?: Ref<number>;
  /** Called with the new value after every click: the `change` event as a listener prop. */
  onChange?: (value: number) => void;
}

/** A counter with an increment button; it emits `change` with the new value. */
export const Counter: Component<CounterProps>;
