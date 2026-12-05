// A small React application that uses what applications use: state, effects, reducers, context, refs, memoisation, transitions with
// Suspense, controlled forms, keyed lists, a portal, an error boundary, a layout observer, fetch and delegated events.
import {
  createElement as h, Component, Fragment, Suspense, createContext, lazy, memo, startTransition, useCallback, useContext, useEffect,
  useId, useMemo, useReducer, useRef, useState, useTransition,
} from "react";
import { createPortal } from "react-dom";

const Theme = createContext("light");
const LazyPanel = lazy(() => import("./lazy-panel.js"));

function todos(state, action) {
  switch (action.type) {
    case "load": return action.items;
    case "add": return [...state, { id: Math.max(0, ...state.map(t => t.id)) + 1, text: action.text, done: false }];
    case "toggle": return state.map(t => (t.id === action.id ? { ...t, done: !t.done } : t));
    case "move": {
      const i = state.findIndex(t => t.id === action.id), j = i + action.by;
      if (i < 0 || j < 0 || j >= state.length) return state;
      const next = state.slice();
      [next[i], next[j]] = [next[j], next[i]];
      return next;
    }
    case "remove": return state.filter(t => t.id !== action.id);
    default: return state;
  }
}

const Row = memo(function Row({ item, dispatch }) {
  return h("li", { "data-id": item.id, className: item.done ? "done" : "" },
    h("label", null,
      h("input", { type: "checkbox", checked: item.done, onChange: () => dispatch({ type: "toggle", id: item.id }) }),
      h("span", { className: "text" }, item.text)),
    h("button", { type: "button", className: "up", "aria-label": "Move up", onClick: () => dispatch({ type: "move", id: item.id, by: -1 }) }, "\u2191"),
    h("button", { type: "button", className: "down", "aria-label": "Move down", onClick: () => dispatch({ type: "move", id: item.id, by: 1 }) }, "\u2193"),
    h("button", { type: "button", className: "remove", "aria-label": "Remove", onClick: () => dispatch({ type: "remove", id: item.id }) }, "\u00d7"));
});

function TodoList({ onEvent }) {
  const [items, dispatch] = useReducer(todos, []);
  const [filter, setFilter] = useState("all");
  const [text, setText] = useState("");
  const inputRef = useRef(null);
  const [loaded, setLoaded] = useState(false);
  useEffect(() => {
    let live = true;
    fetch("/app/items.json").then(r => r.json()).then(list => { if (live) { dispatch({ type: "load", items: list }); setLoaded(true); } });
    return () => { live = false; };
  }, []);
  const shown = useMemo(() => items.filter(t => filter === "all" || (filter === "done") === t.done), [items, filter]);
  const add = useCallback(() => {
    const value = text.trim();
    if (!value) return;
    dispatch({ type: "add", text: value });
    setText("");
    inputRef.current && inputRef.current.focus();
  }, [text]);
  return h("section", { id: "todos" },
    h("h2", null, "Todos"),
    h("div", { className: "filters", role: "group" },
      ["all", "open", "done"].map(f => h("button", { key: f, type: "button", id: "filter-" + f, "aria-pressed": filter === f, onClick: () => setFilter(f) }, f))),
    h("ul", { id: "todo-list" }, loaded ? shown.map(item => h(Row, { key: item.id, item, dispatch })) : h("li", { className: "loading" }, "Loading\u2026")),
    h("div", { className: "add" },
      h("input", {
        id: "todo-text", ref: inputRef, type: "text", placeholder: "New todo", value: text,
        onChange: e => setText(e.target.value),
        onKeyDown: e => { if (e.key === "Enter") { onEvent("keydown:Enter"); add(); } },
        onFocus: () => onEvent("focus:todo-text"), onBlur: () => onEvent("blur:todo-text"),
      }),
      h("button", { type: "button", id: "todo-add", onClick: add }, "Add")),
    h("p", { id: "todo-count" }, items.filter(t => !t.done).length + " open of " + items.length));
}

function validate(v) {
  const errors = {};
  if (v.name.trim().length < 2) errors.name = "Name needs two characters";
  if (!v.agree) errors.agree = "Please agree";
  if (v.bio.length > 40) errors.bio = "Bio is too long";
  return errors;
}

function SignupForm({ onEvent }) {
  const [values, setValues] = useState({ name: "", role: "reader", agree: false, bio: "" });
  const [touched, setTouched] = useState({});
  const [submitted, setSubmitted] = useState(null);
  const id = useId();
  const errors = validate(values);
  const set = (key, value) => setValues(v => ({ ...v, [key]: value }));
  const field = key => ({
    id: "f-" + key,
    onBlur: () => setTouched(t => ({ ...t, [key]: true })),
  });
  return h("form", {
    id: "signup", noValidate: true,
    onSubmit: e => {
      e.preventDefault();
      setTouched({ name: true, agree: true, bio: true });
      if (Object.keys(errors).length === 0) { setSubmitted({ ...values }); onEvent("submit:ok"); } else onEvent("submit:invalid");
    },
    onReset: () => { setValues({ name: "", role: "reader", agree: false, bio: "" }); setTouched({}); setSubmitted(null); },
  },
    h("h2", null, "Sign up"),
    h("label", { htmlFor: "f-name" }, "Name"),
    h("input", { ...field("name"), type: "text", value: values.name, onChange: e => set("name", e.target.value), "aria-describedby": id + "-name" }),
    touched.name && errors.name ? h("span", { className: "error", id: id + "-name" }, errors.name) : null,
    h("label", { htmlFor: "f-role" }, "Role"),
    h("select", { ...field("role"), value: values.role, onChange: e => set("role", e.target.value) },
      h("option", { value: "reader" }, "Reader"), h("option", { value: "writer" }, "Writer"), h("option", { value: "editor" }, "Editor")),
    h("label", { className: "check" },
      h("input", { ...field("agree"), type: "checkbox", checked: values.agree, onChange: e => set("agree", e.target.checked) }), " I agree"),
    touched.agree && errors.agree ? h("span", { className: "error" }, errors.agree) : null,
    h("label", { htmlFor: "f-bio" }, "Bio"),
    h("textarea", { ...field("bio"), rows: 3, value: values.bio, onChange: e => set("bio", e.target.value) }),
    touched.bio && errors.bio ? h("span", { className: "error" }, errors.bio) : null,
    h("div", { className: "buttons" }, h("button", { type: "submit", id: "signup-submit" }, "Submit"), h("button", { type: "reset", id: "signup-reset" }, "Reset")),
    submitted ? h("p", { id: "signup-result" }, "Welcome " + submitted.name + " (" + submitted.role + ")") : null);
}

function Modal({ children, onClose }) {
  const target = document.getElementById("portal-root");
  return createPortal(h("div", { id: "modal", role: "dialog", "aria-label": "Portal" }, children, h("button", { type: "button", id: "modal-close", onClick: onClose }, "Close")), target);
}

class Boundary extends Component {
  constructor(props) { super(props); this.state = { error: null }; }
  static getDerivedStateFromError(error) { return { error }; }
  componentDidCatch(error) { this.props.onCatch && this.props.onCatch(error.message); }
  render() {
    if (this.state.error) {
      return h("div", { id: "boundary-fallback", role: "alert" }, "Something broke: " + this.state.error.message,
        h("button", { type: "button", id: "boundary-reset", onClick: () => { this.setState({ error: null }); this.props.onReset && this.props.onReset(); } }, "Try again"));
    }
    return this.props.children;
  }
}

function Bomb({ armed }) {
  if (armed) throw new Error("boom");
  return h("p", { id: "bomb" }, "Calm");
}

function Measure() {
  const ref = useRef(null);
  const [size, setSize] = useState("unmeasured");
  const [wide, setWide] = useState(false);
  useEffect(() => {
    const el = ref.current;
    const ro = new ResizeObserver(entries => {
      const r = entries[0].contentRect;
      setSize(Math.round(r.width) + "x" + Math.round(r.height));
    });
    ro.observe(el);
    return () => ro.disconnect();
  }, []);
  return h("div", null,
    h("div", { id: "measure-box", ref, style: { width: wide ? 200 : 120, height: 30, background: "#e4e4e7" } }),
    h("span", { id: "measure-size" }, size),
    h("button", { type: "button", id: "measure-toggle", onClick: () => setWide(w => !w) }, "Resize"));
}

function Tools({ onEvent }) {
  const theme = useContext(Theme);
  const [armed, setArmed] = useState(false);
  const [showModal, setShowModal] = useState(false);
  const [showLazy, setShowLazy] = useState(false);
  const [pending, startTransitionHook] = useTransition();
  const [pointer, setPointer] = useState(0);
  return h("section", { id: "tools", "data-theme": theme },
    h("h2", null, "Tools"),
    h("button", { type: "button", id: "portal-toggle", onClick: () => setShowModal(s => !s) }, showModal ? "Hide portal" : "Show portal"),
    showModal ? h(Modal, { onClose: () => setShowModal(false) }, h("p", null, "Rendered in a portal")) : null,
    h("button", { type: "button", id: "lazy-toggle", onClick: () => startTransitionHook(() => setShowLazy(s => !s)) }, pending ? "Working\u2026" : showLazy ? "Unload panel" : "Load panel"),
    h(Suspense, { fallback: h("p", { id: "lazy-fallback" }, "Loading panel\u2026") }, showLazy ? h(LazyPanel, { title: "Lazy" }) : null),
    h("button", { type: "button", id: "arm", onClick: () => setArmed(true) }, "Arm"),
    h(Boundary, { onCatch: m => onEvent("caught:" + m), onReset: () => setArmed(false) }, h(Bomb, { armed })),
    h(Measure, null),
    h("div", { id: "pad", onPointerDown: () => setPointer(n => n + 1) }, "pointer " + pointer));
}

export function App({ onEvent = () => {} }) {
  const [theme, setTheme] = useState("light");
  const [log, setLog] = useState([]);
  const note = useCallback(message => { setLog(l => [...l.slice(-4), message]); onEvent(message); }, [onEvent]);
  return h(Theme.Provider, { value: theme },
    h("div", { id: "app", className: "app " + theme },
      h("header", null,
        h("h1", null, "React sample"),
        h("button", { type: "button", id: "theme-toggle", onClick: () => setTheme(t => (t === "light" ? "dark" : "light")) }, "Theme: " + theme)),
      h(TodoList, { onEvent: note }),
      h(SignupForm, { onEvent: note }),
      h(Tools, { onEvent: note }),
      h("ol", { id: "event-log" }, log.map((m, i) => h("li", { key: i }, m)))));
}
