// What a trace reads from the page, in one plain object. The C# tour reads the same object.
window.__facts = () => {
  const value = (id) => document.getElementById(id).value;
  return {
    values: { name: value("name"), start: value("start"), end: value("end"), guests: value("guests"), locale: value("locale") },
    summary: document.getElementById("summary").textContent,
    errors: [...document.querySelectorAll("#errors li")].map((li) => [li.dataset.path, li.textContent]),
    invalid: [...document.querySelectorAll("[aria-invalid]")].map((e) => e.id),
    result: document.getElementById("result").textContent,
  };
};
