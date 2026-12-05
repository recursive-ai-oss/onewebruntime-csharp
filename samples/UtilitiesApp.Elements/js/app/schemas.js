// The booking form's rules, written once in JavaScript with Zod and read by the page and by C#.
import { z } from "zod";
import { parse, isValid, isBefore } from "date-fns";

/** The page's idea of today: fixed, so a trace and a test see the same distances. Local midnight. */
export const today = new Date(2026, 11, 5);

const dayFormat = "yyyy-MM-dd";
/** A date field's text as a date, or an invalid date. */
export function readDay(text) {
  return parse(text, dayFormat, today);
}

const day = z.string({ error: "Pick a date" }).refine((text) => isValid(readDay(text)), "Pick a date");

export const bookingSchema = z
  .object({
    name: z.string({ error: "Enter a name" }).min(2, "Name needs at least 2 letters"),
    start: day,
    end: day,
    guests: z.number({ error: "Enter the number of guests" }).int("Guests are whole people").min(1, "At least one guest").max(8, "At most 8 guests"),
  })
  .refine((b) => !isBefore(readDay(b.start), today), { path: ["start"], message: "Arrival is in the past" })
  .refine((b) => isBefore(readDay(b.start), readDay(b.end)), { path: ["end"], message: "Leave after you arrive" });
