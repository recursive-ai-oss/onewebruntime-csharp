// The page's editors: CodeMirror 6's basic setup with the JavaScript language, a 2,000-line document, a read-only editor beside it, and the state a trace compares.
// CodeMirror comes from npm (resolved by the build); nothing here is specific to a host.
import { EditorView, basicSetup } from "codemirror";
import { EditorState } from "@codemirror/state";
import { drawSelection } from "@codemirror/view";
import { javascript } from "@codemirror/lang-javascript";
import { completionStatus, currentCompletions } from "@codemirror/autocomplete";

// The time of the last thing an editor did or was asked to do: the page is "idle" when updates, measuring and the completion delays have finished.
let lastActivity = performance.now();
export const touch = () => { lastActivity = performance.now(); };
export const lastActivityTime = () => lastActivity;
export const idle = () => performance.now() - lastActivity > 300;

/** A document of `lines` lines of JavaScript, the same every time. */
export function makeDoc(lines) {
  const out = [];
  for (let i = 1; i <= lines; i++) {
    switch (i % 5) {
      case 1: out.push(`function item${i}(a, b) {`); break;
      case 2: out.push(`  const total = a + b * ${i};`); break;
      case 3: out.push(`  // line ${i}: a comment that is a little longer than the others`); break;
      case 4: out.push(`  return [total, "item ${i}", { index: ${i} }];`); break;
      default: out.push("}"); break;
    }
  }
  return out.join("\n");
}

const setup = (extra = []) => [
  basicSetup,
  javascript(),
  // A steady caret: a blinking one would make every capture a coin toss.
  drawSelection({ cursorBlinkRate: 0 }),
  // The editor fills its box; the scroller inside it scrolls.
  EditorView.theme({ "&": { height: "100%" } }),
  EditorView.updateListener.of(touch),
  ...extra,
];

export const views = {};

function mount(id, doc, extensions) {
  const parent = document.getElementById(id);
  const view = new EditorView({ parent, state: EditorState.create({ doc, extensions }) });
  views[id] = view;
  return view;
}

export function mountAll() {
  mount("main-editor", makeDoc(2000), setup());
  mount("readonly-editor", "// read only\nconst answer = 42;\nconsole.log(answer);\n", setup([EditorState.readOnly.of(true), EditorView.editable.of(false)]));
  document.addEventListener("keydown", touch, true);
  document.addEventListener("mousedown", touch, true);
  document.addEventListener("wheel", touch, true);
}

/** The editor on the page that is typed into. */
export const mainView = () => views["main-editor"];

/** The read-only editor. */
export const readOnlyView = () => views["readonly-editor"];

const hash = (s) => { let h = 5381; for (let i = 0; i < s.length; i++) h = ((h * 33) ^ s.charCodeAt(i)) >>> 0; return h; };

/** What a user can see of an editor and what a trace compares. */
export function facts(id) {
  const view = views[id];
  const state = view.state;
  const doc = state.doc;
  const top = view.scrollDOM.scrollTop;
  const first = doc.lineAt(view.lineBlockAtHeight(top).from).number;
  const last = doc.lineAt(view.lineBlockAtHeight(top + view.scrollDOM.clientHeight - 1).from).number;
  const head = state.selection.main.head;
  return {
    length: doc.length,
    lines: doc.lines,
    hash: hash(doc.toString()),
    headLine: doc.lineAt(head).text,
    selection: state.selection.ranges.map((r) => [r.anchor, r.head]),
    selected: state.sliceDoc(state.selection.main.from, state.selection.main.to),
    visible: [first, last],
    scrollTop: Math.round(top),
    completion: completionStatus(state),
    options: currentCompletions(state).slice(0, 8).map((c) => c.label),
    focused: view.hasFocus,
    active: document.activeElement ? document.activeElement.tagName.toLowerCase() + "." + (document.activeElement.getAttribute("class") ?? "") + "[" + (document.activeElement.getAttribute("name") ?? "") + "]" : null,
    panel: !!view.dom.querySelector(".cm-panel.cm-search"),
    matches: view.dom.querySelectorAll(".cm-searchMatch").length,
    activeLine: view.dom.querySelector(".cm-activeLine")?.textContent ?? null,
    domLines: view.contentDOM.querySelectorAll(".cm-line").length,
    gutters: [...(view.dom.querySelector(".cm-lineNumbers")?.textContent.split("\n") ?? [])].slice(0, 3),
    errors: window.__errors.length,
    // What a click position maps to depends on these: the width of a character, the line height and where the text starts.
    metrics: [view.defaultCharacterWidth, view.defaultLineHeight, Math.round(view.contentDOM.getBoundingClientRect().left * 100) / 100],
    matchingBracket: view.dom.querySelectorAll(".cm-matchingBracket").length,
  };
}

// Errors the page did not catch: a trace compares their number (none, in a page that works) and a person reads the first.
window.__errors = [];
window.addEventListener("error", (e) => { window.__errors.push(String(e.message) + " @" + String(e.error && e.error.stack || "").split("\n").slice(0, 6).join(" | ")); });
window.__views = views;
window.__facts = () => ({ main: facts("main-editor"), readOnly: facts("readonly-editor") });

// Where things are in viewport CSS pixels, for writing the steps of a trace.
window.__geometry = () => {
  const out = {};
  for (const [id, view] of Object.entries(views)) {
    const r = (e) => { const b = e.getBoundingClientRect(); return [b.left, b.top, b.width, b.height].map((v) => Math.round(v * 100) / 100); };
    out[id] = { editor: r(view.dom), content: r(view.contentDOM), scroller: r(view.scrollDOM), firstLine: r(view.contentDOM.querySelector(".cm-line")), gutter: r(view.dom.querySelector(".cm-gutters")), lineHeight: view.defaultLineHeight, charWidth: view.defaultCharacterWidth };
  }
  return out;
};
