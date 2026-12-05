// window.__facts(): what a user can see of the page, as one plain object; the Chrome trace and the C# tour build the same object.
(function () {
  const q = (s) => document.querySelector(s);
  function deepActive() {
    let a = document.activeElement, path = [];
    while (a) {
      path.push((a.id ? a.tagName.toLowerCase() + "#" + a.id : a.tagName.toLowerCase()));
      a = a.shadowRoot && a.shadowRoot.activeElement;
    }
    return path.join(" > ");
  }
  function form(id) {
    const f = q(id), out = {};
    for (const [k, v] of new FormData(f)) out[k] = String(v);
    return out;
  }
  // The last value an <sl-menu> reported through sl-select, for the menu step.
  let lastSelect = null;
  document.addEventListener("sl-select", (e) => { lastSelect = e.detail.item.value; });
  window.__facts = function () {
    const sl = (id) => q(id);
    return {
      focus: deepActive(),
      slForm: form("#sl-form"),
      waForm: form("#wa-form"),
      slName: { value: sl("#sl-name").value, valid: sl("#sl-name").checkValidity(), invalid: sl("#sl-name").hasAttribute("data-invalid") },
      slSize: sl("#sl-size").value,
      slAgree: sl("#sl-agree").checked,
      slNotify: sl("#sl-notify").checked,
      slPlan: sl("#sl-plan").value,
      slVolume: sl("#sl-volume").value,
      dialogOpen: sl("#sl-dialog").open,
      drawerOpen: sl("#sl-drawer").open,
      tab: sl("#sl-tabs").querySelector("sl-tab[active]")?.getAttribute("panel") ?? null,
      detailsOpen: sl("#sl-details").open,
      dropdownOpen: sl("#sl-dropdown").open,
      menuSelected: lastSelect,
      treeExpanded: sl("#sl-tree-a").expanded,
      treeSelected: [...document.querySelectorAll("#sl-tree sl-tree-item")].filter((i) => i.selected).map((i) => i.childNodes[0].textContent.trim()),
      tooltipOpen: sl("#sl-tooltip").open,
      alertOpen: sl("#sl-alert").open,
      waTab: q("#wa-tabs").querySelector("wa-tab[active]")?.getAttribute("panel") ?? null,
    };
  };
})();
