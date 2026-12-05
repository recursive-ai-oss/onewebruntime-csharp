// The page's entry module: defines the Material Web elements the page uses. Bare specifiers resolve through the import map the build wrote.
import "@material/web/button/elevated-button.js";
import "@material/web/button/filled-button.js";
import "@material/web/button/filled-tonal-button.js";
import "@material/web/button/outlined-button.js";
import "@material/web/button/text-button.js";
import "@material/web/checkbox/checkbox.js";
import "@material/web/chips/assist-chip.js";
import "@material/web/chips/chip-set.js";
import "@material/web/chips/filter-chip.js";
import "@material/web/dialog/dialog.js";
import "@material/web/divider/divider.js";
import "@material/web/fab/fab.js";
import "@material/web/icon/icon.js";
import "@material/web/iconbutton/icon-button.js";
import "@material/web/list/list.js";
import "@material/web/list/list-item.js";
import "@material/web/menu/menu.js";
import "@material/web/menu/menu-item.js";
import "@material/web/progress/circular-progress.js";
import "@material/web/progress/linear-progress.js";
import "@material/web/radio/radio.js";
import "@material/web/select/outlined-select.js";
import "@material/web/select/select-option.js";
import "@material/web/slider/slider.js";
import "@material/web/switch/switch.js";
import "@material/web/tabs/primary-tab.js";
import "@material/web/tabs/tabs.js";
import "@material/web/textfield/filled-text-field.js";
import "@material/web/textfield/outlined-text-field.js";

// The events the menu and the dialog dispatch after their animations, in order: what a trace waits for.
// Roboto 400 and 500 (Latin): the style sheet comes from the npm package through the import map's path, the font files from its own url() references.
for (const weight of ["400", "500"]) {
  const link = document.createElement("link");
  link.rel = "stylesheet";
  link.href = "/_npm/@fontsource/roboto@5.3.0/latin-" + weight + ".css";
  document.head.append(link);
}

window.__events = [];
for (const id of ["menu", "dialog"]) {
  const el = document.getElementById(id);
  for (const type of ["open", "opened", "close", "closed", "cancel"]) {
    el.addEventListener(type, () => window.__events.push(id + ":" + type));
  }
}

window.__materialReady = true;
