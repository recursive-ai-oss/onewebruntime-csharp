// The bridge module of the browser backend. Every web API call from C# arrives here as (page object, member name, arguments);
// the page does the work with its own objects, so Web IDL conversions (WebIDL §3.2) are the browser's.

let dispatcher = null;
const known = new Set();
const ids = new WeakMap();
let nextId = 1;

export function setDispatcher(fn) { dispatcher = fn; }
export function setKnown(names) { for (const n of names) known.add(n); }

// A stable number per page object, so one object has one C# instance even when the runtime hands out a new proxy for it.
export function idOf(o) {
  o = open(o);
  let id = ids.get(o);
  if (id === undefined) { id = nextId++; ids.set(o, id); }
  return id;
}

// The nearest interface the C# side knows, found along the prototype chain (a custom element class from script reports HTMLElement).
export function typeName(o) {
  o = open(o);
  for (let p = Object.getPrototypeOf(o); p !== null; p = Object.getPrototypeOf(p)) {
    if (!Object.prototype.hasOwnProperty.call(p, 'constructor')) continue;
    const c = p.constructor;
    if (typeof c === 'function' && known.has(c.name) && globalThis[c.name] === c) return c.name;
  }
  return null;
}

// The tag name of a custom element (a name with a dash), which is how a typed proxy class is chosen for it.
export function tagName(o) {
  o = open(o);
  const n = o.localName;
  return typeof n === 'string' && n.includes('-') ? n : null;
}

// A DOMException thrown by the page reaches C# as an error whose message names it, which the C# side turns into a DomException (DOM §2.1).
// Any other Error keeps its name, message and the page's stack text (owr-err:<name>:<message length>:<message><stack>), so C# can map TypeError and
// RangeError to their .NET exceptions and a failure awaited from C# shows the page's frames beside the .NET ones.
function convert(e) {
  // An error already described (it crossed the bridge before, as a nested call) passes through as it is.
  if (e instanceof Error && /^owr-(err|dom):/.test(String(e.message))) return e;
  if (e instanceof DOMException) return new Error('owr-dom:' + e.name + ':' + e.code + ':' + e.message);
  if (e instanceof Error) {
    const m = String(e.message);
    return new Error('owr-err:' + e.name + ':' + m.length + ':' + m + '\n' + String(e.stack ?? ''));
  }
  return e;
}
const guard = (f) => (...a) => { try { return f(...a); } catch (e) { throw convert(e); } };
const guardAsync = (f) => async (...a) => { try { return await f(...a); } catch (e) { throw convert(e); } };

// A trailing null is an absent optional argument: Web IDL converts undefined to null for a nullable type, so dropping it changes nothing.
function trim(a) {
  let n = a.length;
  while (n > 0 && (a[n - 1] === null || a[n - 1] === undefined)) n--;
  return openAll(n === a.length ? a : a.slice(0, n));
}

export function global(name) { return globalThis[name]; }
// The objects and arrays C# builds for a call travel in a box: the runtime marks an object it hands to managed code with a symbol-keyed property of its own,
// which a library that lists an object's own keys (a schema's shape, say) would read as an entry.
// The page object inside a box (or the object itself), for managed code that talks to the page directly.
export function unbox(o) { return open(o); }
export function arrayOf(items) { return new Box(items.map((v) => open(v))); }
export function newObject() { return new Box({}); }
// The runtime cannot hand a script function or Error to managed code as an untyped value (it refuses a function, and turns an Error into an exception
// object), so such a value that crosses as a result travels in a box, one per value so its identity holds, and every call that takes a target or an
// argument opens the box. An array result crosses as a managed array of its items, so a value inside it needs its box too (Solid's signal is a pair of
// functions).
class Box { constructor(f) { this.f = f; } }
const boxes = new WeakMap();
// A typed array or buffer is boxed too: the runtime has no untyped marshalling for one.
const needsBox = (v) => typeof v === 'function' || (typeof v === 'object' && v !== null && !(v instanceof Box) && !(v instanceof Date) && !(v instanceof Promise) && !Array.isArray(v));
const box = (v) => {
  if (Array.isArray(v)) return v.map((x) => box(x));
  if (!needsBox(v)) return v;
  let b = boxes.get(v);
  if (!b) { b = new Box(v); boxes.set(v, b); }
  return b;
};
// Opens a box that is leaving for the page, at any depth: a box, or an array that holds boxes or arrays (a list of extensions that came from the page as a
// managed array and goes back as one). Arrays are opened in place, so one the page owns keeps its identity; a box is never put into a page object.
function open(v, depth = 0) {
  if (v instanceof Box) v = v.f;
  if (Array.isArray(v) && depth < 32) {
    for (let i = 0; i < v.length; i++) {
      const item = v[i];
      if (item instanceof Box || Array.isArray(item)) v[i] = open(item, depth + 1);
    }
  }
  return v;
}
const openAll = (a) => a.map((v) => open(v));

function _construct(name, a) { return box(new globalThis[name](...trim(a))); }
function _get(o, n) { return box(open(o)[n]); }
function _getStrings(o, n) { return Array.from(open(o)[n]); }
function _getObjects(o, n) { return Array.from(open(o)[n]); }
function _set(o, n, v) { open(o)[n] = open(v); }
function _invoke(o, n, a) { const t = open(o); return box(t[n](...trim(a))); }
function _invokeVoid(o, n, a) { const t = open(o); t[n](...trim(a)); }
function _invokeStrings(o, n, a) { const t = open(o); return Array.from(t[n](...trim(a))); }
function _invokeObjects(o, n, a) { const t = open(o); return Array.from(t[n](...trim(a))); }
async function _invokeAsync(o, n, a) { const t = open(o); return box(await t[n](...trim(a))); }
async function _invokeVoidAsync(o, n, a) { const t = open(o); await t[n](...trim(a)); }
export function constructWith(c, a) { return new (open(c))(...trim(a)); }
export function isArray(v) { return Array.isArray(open(v)); }
export function toAnyArray(v) { return Array.from(open(v), box); }
export function keys(o) { return Object.keys(open(o)); }
async function _callAsync(f, a) { return box(await open(f)(...openAll(a))); }
async function _asTask(p) { return box(await open(p)); }
export function call(f, a) { return box(open(f)(...openAll(a))); }

// A page function that calls back into C# with the id the C# side gave it. All its arguments cross, as one array, and the C# result comes back
// as the function's result (a promise when C# returned a task).
export function makeFunction(id) {
  return (...a) => {
    const r = dispatcher(id, a);
    return r instanceof Promise ? r.then(open) : open(r);
  };
}

// This module is loaded from a data: URL, so a path specifier would resolve against that; make it absolute against the page first.
// Bare specifiers stay as they are for the page's import map.
export function importModule(specifier) {
  const isPath = specifier.startsWith('/') || specifier.startsWith('./') || specifier.startsWith('../');
  return import(isPath ? new URL(specifier, document.baseURI).href : specifier);
}

export function addImportMap(json) {
  const s = document.createElement('script');
  s.type = 'importmap';
  s.textContent = json;
  document.head.appendChild(s);
}

// Adds a script element and settles when it has run (classic or module, inline or from a URL), or rejects when it fails to load.
export function addScript(source, isModule, isUrl) {
  return new Promise((resolve, reject) => {
    const s = document.createElement('script');
    if (isModule) s.type = 'module';
    s.addEventListener('error', () => reject(new Error('The script failed to load: ' + (isUrl ? source : 'inline'))), { once: true });
    if (isUrl) {
      s.addEventListener('load', () => resolve(), { once: true });
      s.src = source;
      document.head.appendChild(s);
    } else {
      s.textContent = source;
      document.head.appendChild(s);
      // An inline script has no load event; module scripts run after the current task, classic ones already ran.
      setTimeout(resolve, 0);
    }
  });
}

// The values of an object's iterator, and the flattened key and value pairs of a pair iterator (a copy, read once).
export function iterateStrings(o) { return Array.from(open(o), String); }
export function iterateObjects(o) { return Array.from(open(o)); }
// The flattened key and value pairs of a pair iterator whose values are not strings (a File or a string): keys as text, values as they are.
export function iterateEntries(o) { const out = []; for (const [k, v] of open(o)) { out.push(String(k), v); } return out; }
export function iteratePairs(o) { const out = []; for (const [k, v] of open(o)) { out.push(String(k), String(v)); } return out; }

// The bytes a typed array, DataView or ArrayBuffer covers, as a plain array of numbers (a copy).
export function bytesOf(v) {
  v = open(v);
  return Array.from(ArrayBuffer.isView(v) ? new Uint8Array(v.buffer, v.byteOffset, v.byteLength) : new Uint8Array(v));
}

// Runs a classic script in the page's global scope and returns its completion value as text (indirect eval, ECMA-262 19.2.1.1: global scope, sloppy mode).
export const evaluate = (source) => { try { return String((0, eval)(source)); } catch (e) { throw convert(e); } };

// Settles after the page's microtasks and the next task, which is when a framework's scheduled update has happened.
export function whenSettled() { return new Promise((r) => setTimeout(r, 0)); }

export const construct = guard(_construct);
export const get = guard(_get);
export const getStrings = guard(_getStrings);
export const getObjects = guard(_getObjects);
export const set = guard(_set);
export const invoke = guard(_invoke);
export const invokeVoid = guard(_invokeVoid);
export const invokeStrings = guard(_invokeStrings);
export const invokeObjects = guard(_invokeObjects);
export const invokeAsync = guardAsync(_invokeAsync);
export const invokeVoidAsync = guardAsync(_invokeVoidAsync);
export const callAsync = guardAsync(_callAsync);
export const asTask = guardAsync(_asTask);
