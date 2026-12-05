import { ZodType } from "zod";

/** What the booking form collects: dates are `yyyy-mm-dd` text, as a date input holds them. */
export interface Booking {
  name: string;
  start: string;
  end: string;
  guests: number;
}

/** The page's idea of today: a fixed local date, so distances are repeatable. */
export const today: Date;

/** The booking form's rules, written in JavaScript with Zod. */
export const bookingSchema: ZodType<Booking>;

/** A date field's text (`yyyy-mm-dd`) as a date; an invalid date when it is not one. */
export function readDay(text: string): Date;
