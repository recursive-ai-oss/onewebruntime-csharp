import { Accessor, Component } from "solid-js";

/** What the counter component reads from its props. */
export interface CounterProps {
  /** The text before the value. */
  label?: string;
  /** The first value; a new one resets the counter. */
  start?: number;
  /** What a click adds. */
  step?: number;
  /** Called with the new value after every click. */
  onChange?: (value: number) => void;
}

/** A counter with an increment button. */
export const Counter: Component<CounterProps>;

/** What the readout reads from its props. */
export interface ReadoutProps {
  /** A signal's getter: the readout shows its value and follows it. */
  source: Accessor<number>;
}

/** Shows the current value of a signal. */
export const Readout: Component<ReadoutProps>;
