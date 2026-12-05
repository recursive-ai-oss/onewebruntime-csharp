// What a user can see of the page, as one plain object: the sample's tour and the Chrome trace read the same thing.
window.__facts = () => {
  const $ = (id) => document.getElementById(id);
  const active = () => {
    const path = [];
    let a = document.activeElement;
    while (a) {
      path.push(a.localName + (a.id ? "#" + a.id : ""));
      a = a.shadowRoot ? a.shadowRoot.activeElement : null;
    }
    return path.join(">");
  };
  const field = (id) => {
    const f = $(id);
    return { value: f.value, valid: f.validity.valid, error: f.error, errorText: f.errorText, label: f.label };
  };
  const form = new FormData($("form"));
  return {
    active: active(),
    name: field("name"),
    email: field("email"),
    colour: { value: $("colour").value, index: $("colour").selectedIndex, text: $("colour").displayText },
    agree: $("agree").checked,
    sizes: ["size-s", "size-m", "size-l"].map((id) => $(id).checked),
    notify: $("notify").selected,
    volume: $("volume").value,
    volumeInput: $("volume").shadowRoot.querySelector("input.end").value,
    chips: ["chip-a", "chip-b"].map((id) => $(id).selected),
    fav: $("fav").selected,
    tab: $("tabs").activeTabIndex,
    menuOpen: $("menu").open,
    dialogOpen: $("dialog").open,
    dialogReturn: $("dialog").returnValue,
    formData: [...form.entries()].map(([k, v]) => k + "=" + v).join("&"),
    events: window.__events.join(","),
    status: $("status").textContent,
  };
};
