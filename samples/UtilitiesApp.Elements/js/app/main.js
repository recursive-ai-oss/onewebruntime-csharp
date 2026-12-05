// A booking form: the dates are read and shown with date-fns in the chosen language, the fields are checked with Zod, and the errors are listed.
import { format, formatDistance, differenceInCalendarDays } from "date-fns";
import { enUS, de, fr } from "date-fns/locale";
import { bookingSchema, today, readDay } from "./schemas.js";

const locales = { en: enUS, de, fr };
const app = document.getElementById("app");
app.innerHTML = `
<form id="booking" novalidate>
  <label>Name <input id="name" name="name" type="text" autocomplete="off"></label>
  <label>Arrive <input id="start" name="start" type="date"></label>
  <label>Leave <input id="end" name="end" type="date"></label>
  <label>Guests <input id="guests" name="guests" type="number" min="1" max="8"></label>
  <label>Language <select id="locale"><option value="en">English</option><option value="de">Deutsch</option><option value="fr">Fran\u00e7ais</option></select></label>
  <button id="submit" type="submit">Book</button>
</form>
<p id="summary"></p>
<ul id="errors"></ul>
<p id="result"></p>`;

const $ = (id) => document.getElementById(id);
const fields = { name: $("name"), start: $("start"), end: $("end"), guests: $("guests") };

window.__state = { errors: [], summary: "", result: "", updates: 0 };

function read() {
  return {
    name: fields.name.value,
    start: fields.start.value,
    end: fields.end.value,
    guests: fields.guests.value === "" ? undefined : Number(fields.guests.value),
  };
}

function summarize(data, locale) {
  const start = readDay(data.start);
  const end = readDay(data.end);
  if (isNaN(start) || isNaN(end)) return data.start && !isNaN(start) ? format(start, "PPPP", { locale }) : "";
  const nights = differenceInCalendarDays(end, start);
  return `${format(start, "PPPP", { locale })} \u2192 ${format(end, "PPP", { locale })}, ${nights} ${nights === 1 ? "night" : "nights"}, ${formatDistance(start, today, { locale, addSuffix: true })}`;
}

function update() {
  const locale = locales[$("locale").value];
  const data = read();
  const result = bookingSchema.safeParse(data);
  const issues = result.success ? [] : result.error.issues.map((i) => ({ path: i.path.join("."), message: i.message }));
  $("errors").replaceChildren(...issues.map((i) => {
    const li = document.createElement("li");
    li.dataset.path = i.path;
    li.textContent = i.message;
    return li;
  }));
  for (const [name, input] of Object.entries(fields)) {
    if (issues.some((i) => i.path === name)) input.setAttribute("aria-invalid", "true");
    else input.removeAttribute("aria-invalid");
  }
  const summary = summarize(data, locale);
  $("summary").textContent = summary;
  window.__state.errors = issues;
  window.__state.summary = summary;
  window.__state.updates++;
  return result;
}

$("booking").addEventListener("input", update);
$("booking").addEventListener("change", update);
$("booking").addEventListener("submit", (event) => {
  event.preventDefault();
  const result = update();
  const locale = locales[$("locale").value];
  $("result").textContent = result.success
    ? `Booked for ${result.data.guests} on ${format(readDay(result.data.start), "PPP", { locale })}`
    : `${window.__state.errors.length} problems`;
  window.__state.result = $("result").textContent;
});
update();
window.__ready = true;
