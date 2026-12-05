// A small Solid 2 application that uses what applications use: signals, memos, effects, a store, keyed and non-keyed lists, Show and
// Switch, a portal, a Loading boundary over an async memo that calls fetch, an Errored boundary, context, controlled inputs and
// delegated events. The templates are tagged templates (@solidjs/html), so no compiler runs at build time.
import {
  createSignal, createMemo, createEffect, createStore, createContext, useContext, onSettled, For, Show, Switch, Match, Loading, Errored,
} from "solid-js";
import { Portal } from "@solidjs/web";
import html from "@solidjs/html";

// Capitalised names in a template resolve through this registry, so a template reads like markup.
const tpl = html.define({ For, Show, Switch, Match, Loading, Errored, Portal });

// Context: the theme belongs to the subtree under <Theme>. The value is an object of accessors, so consumers stay reactive.
const Theme = createContext({ theme: () => "light" });

function TodoList(props) {
  const [todos, setTodos] = createStore([
    { id: 1, text: "Write the sample", done: true },
    { id: 2, text: "Compare with Chrome", done: false },
    { id: 3, text: "Drive it from C#", done: false },
  ]);
  const [filter, setFilter] = createSignal("all");
  const [draft, setDraft] = createSignal("");
  let nextId = 4;
  const visible = createMemo(() => (filter() === "open" ? todos.filter((t) => !t.done) : todos.slice()));
  const open = createMemo(() => todos.filter((t) => !t.done).length);

  const add = () => {
    const text = draft().trim();
    if (!text) return;
    const todo = { id: nextId++, text, done: false };
    setTodos((s) => { s.push(todo); });
    setDraft("");
    props.onEvent("added:" + text);
  };
  const toggle = (id) => setTodos((s) => { const t = s.find((x) => x.id === id); t.done = !t.done; });
  const moveDown = (id) => setTodos((s) => {
    const i = s.findIndex((x) => x.id === id);
    if (i < 0 || i === s.length - 1) return;
    const next = s.map((x) => ({ id: x.id, text: x.text, done: x.done }));
    [next[i], next[i + 1]] = [next[i + 1], next[i]];
    return next;
  });

  return tpl`
    <section id="todos">
      <h2>Todos</h2>
      <input id="todo-text" type="text" placeholder="What needs doing?" value=${() => draft()}
        onInput=${(e) => setDraft(e.currentTarget.value)}
        onKeyDown=${(e) => { if (e.key === "Enter") add(); }} />
      <button type="button" id="todo-add" onClick=${(e) => add()}>Add</button>
      <div class="filters">
        <button type="button" id="filter-all" aria-pressed=${() => String(filter() === "all")} onClick=${(e) => setFilter("all")}>All</button>
        <button type="button" id="filter-open" aria-pressed=${() => String(filter() === "open")} onClick=${(e) => setFilter("open")}>Open</button>
      </div>
      <ul id="todo-list">
        <For each=${visible}>
          ${(todo) => tpl`
            <li data-id=${() => String(todo.id)} class=${() => ({ done: todo.done })}>
              <input type="checkbox" checked=${() => todo.done} onChange=${(e) => toggle(todo.id)} />
              <span class="text">${() => todo.text}</span>
              <button type="button" class="down" onClick=${(e) => moveDown(todo.id)}>Down</button>
            </li>`}
        </For>
      </ul>
      <p id="todo-count">${open} open of ${() => todos.length}</p>
    </section>`;
}

function SignupForm(props) {
  const [form, setForm] = createStore({ name: "", role: "reader", agree: false, bio: "" });
  const [submitted, setSubmitted] = createSignal(false);
  const [result, setResult] = createSignal("");
  // Writes land when the batch flushes, so the submit handler validates from the values it holds, and the memo only mirrors that for the page.
  const validate = () => {
    const list = [];
    if (form.name.trim().length < 2) list.push("Name needs two characters");
    if (!form.agree) list.push("Please agree");
    return list;
  };
  const errors = createMemo(() => (submitted() ? validate() : []));
  const reset = () => {
    setForm((s) => { s.name = ""; s.role = "reader"; s.agree = false; s.bio = ""; });
    setSubmitted(false);
    setResult("");
  };
  return tpl`
    <form id="signup" onSubmit=${(e) => {
      e.preventDefault();
      setSubmitted(true);
      if (validate().length === 0) {
        setResult("Welcome " + form.name + " (" + form.role + ")");
        props.onEvent("signup:" + form.name);
      } else {
        setResult("");
      }
    }}>
      <h2>Sign up</h2>
      <label>Name <input id="f-name" type="text" value=${() => form.name} onInput=${(e) => setForm((s) => { s.name = e.currentTarget.value; })} /></label>
      <label>Role
        <select id="f-role" value=${() => form.role} onChange=${(e) => setForm((s) => { s.role = e.currentTarget.value; })}>
          <option value="reader">Reader</option>
          <option value="writer">Writer</option>
          <option value="admin">Admin</option>
        </select>
      </label>
      <label><input id="f-agree" type="checkbox" checked=${() => form.agree} onChange=${(e) => setForm((s) => { s.agree = e.currentTarget.checked; })} /> I agree</label>
      <label>Bio <textarea id="f-bio" rows="2" value=${() => form.bio} onInput=${(e) => setForm((s) => { s.bio = e.currentTarget.value; })}></textarea></label>
      <For each=${errors}>${(message) => tpl`<span class="error">${message}</span>`}</For>
      <button type="submit" id="signup-submit">Join</button>
      <button type="button" id="signup-reset" onClick=${(e) => reset()}>Reset</button>
      <p id="signup-result">${result}</p>
    </form>`;
}

function Tabs() {
  const [tab, setTab] = createSignal("a");
  const [tags, setTags] = createSignal(["alpha", "beta", "gamma"]);
  const names = { a: "Tab A", b: "Tab B", c: "Tab C" };
  return tpl`
    <section id="tabs">
      <h2>Views</h2>
      <div class="tab-buttons">
        <${For} each=${() => Object.keys(names)}>
          ${(key) => tpl`<button type="button" id=${"tab-" + key} aria-pressed=${() => String(tab() === key)} onClick=${(e) => setTab(key)}>${names[key]}</button>`}
        <//>
      </div>
      <div id="tab-view">
        <${Switch} fallback=${tpl`<p>Nothing selected</p>`}>
          <${Match} when=${() => tab() === "a"}><p>First view</p><//>
          <${Match} when=${() => tab() === "b"}><p>Second view</p><//>
        <//>
      </div>
      <ul id="tag-list">
        <${For} each=${tags} keyed=${false}>
          ${(tag, i) => tpl`<li>${i}:${tag}</li>`}
        <//>
      </ul>
      <button type="button" id="tags-reverse" onClick=${(e) => setTags((t) => t.slice().reverse())}>Reverse tags</button>
      <button type="button" id="tags-add" onClick=${(e) => setTags((t) => [...t, "tag" + (t.length + 1)])}>Add tag</button>
    </section>`;
}

// The async part: a memo that calls fetch. Reading it under <Loading> shows the fallback until the first answer; later pages keep the old list
// on screen until the new one arrives.
function Remote() {
  const [page, setPage] = createSignal(1);
  const items = createMemo(() => {
    const n = page();
    return fetch("/app/items-" + n + ".json").then((response) => response.json());
  });
  return tpl`
    <section id="remote">
      <h2>Remote</h2>
      <${Loading} fallback=${tpl`<p id="remote-fallback">Loading items…</p>`}>
        <ul id="remote-list">
          <${For} each=${items}>${(item) => tpl`<li>${() => item.name}</li>`}<//>
        </ul>
      <//>
      <button type="button" id="remote-next" onClick=${(e) => setPage((p) => (p === 1 ? 2 : 1))}>Page <span id="remote-page">${page}</span></button>
    </section>`;
}

function Bomb(props) {
  return tpl`<p id="bomb">${() => { if (props.armed) throw new Error("boom"); return "Calm"; }}</p>`;
}

function Tools(props) {
  const { theme } = useContext(Theme);
  const [armed, setArmed] = createSignal(false);
  const [modal, setModal] = createSignal(false);
  const [pointer, setPointer] = createSignal(0);
  return tpl`
    <section id="tools" data-theme=${theme}>
      <h2>Tools</h2>
      <button type="button" id="portal-toggle" onClick=${(e) => setModal((m) => !m)}>${() => (modal() ? "Hide portal" : "Show portal")}</button>
      <${Show} when=${modal}>
        <${Portal} mount=${document.getElementById("portal-root")}>
          <div id="modal"><p>Rendered in a portal</p><button type="button" id="modal-close" onClick=${(e) => setModal(false)}>Close</button></div>
        <//>
      <//>
      <button type="button" id="arm" onClick=${(e) => setArmed(true)}>Arm</button>
      <${Errored} fallback=${(error, reset) => {
        const message = error().message;
        onSettled(() => props.onEvent("caught:" + message));
        return tpl`<div id="boundary-fallback">Something broke: ${() => error().message}<button type="button" id="boundary-reset" onClick=${(e) => { setArmed(false); reset(); }}>Try again</button></div>`;
      }}>
        <${Bomb} armed=${armed} />
      <//>
      <div id="pad" onPointerDown=${(e) => setPointer((n) => n + 1)}>${() => "pointer " + pointer()}</div>
    </section>`;
}

export function App(props) {
  const [theme, setTheme] = createSignal("light");
  const [log, setLog] = createSignal([]);
  const note = (message) => { setLog((l) => [...l.slice(-4), message]); props.onEvent(message); };
  return tpl`
    <${Theme} value=${{ theme }}>
      <div id="app" class=${() => "app " + theme()}>
        <header>
          <h1>Solid sample</h1>
          <button type="button" id="theme-toggle" onClick=${(e) => setTheme((t) => (t === "light" ? "dark" : "light"))}>${() => "Theme: " + theme()}</button>
        </header>
        <${TodoList} onEvent=${note} />
        <${SignupForm} onEvent=${note} />
        <${Tabs} />
        <${Remote} />
        <${Tools} onEvent=${note} />
        <ol id="event-log"><${For} each=${log} keyed=${false}>${(m) => tpl`<li>${m}</li>`}<//></ol>
      </div>
    <//>`;
}
