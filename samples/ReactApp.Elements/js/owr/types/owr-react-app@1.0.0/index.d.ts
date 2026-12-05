import { FunctionComponent } from "react";

/** What the counter component takes. */
export interface CounterProps {
  /** The text before the value. */
  label?: string;
  /** The value the counter starts at; a new value resets it. */
  start?: number;
  /** How much one click adds. */
  step?: number;
  /** Called with the new value after every click. */
  onChange?: (value: number) => void;
}

/** A counter with an increment button. */
export const Counter: FunctionComponent<CounterProps>;
