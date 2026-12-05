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
  let id = ids.get(o);
  if (id === undefined) { id = nextId++; ids.set(o, id); }
  return id;
}

// The nearest interface the C# side knows, found along the prototype chain (a custom element class from script reports HTMLElement).
export function typeName(o) {
  for (let p = Object.getPrototypeOf(o); p !== null; p = Object.getPrototypeOf(p)) {
    if (!Object.prototype.hasOwnProperty.call(p, 'constructor')) continue;
    const c = p.constructor;
    if (typeof c === 'function' && known.has(c.name) && globalThis[c.name] === c) return c.name;
  }
  return null;
}

// The tag name of a custom element (a name with a dash), which is how a typed proxy class is chosen for it.
export function tagName(o) {
  const n = o.localName;
  return typeof n === 'string' && n.includes('-') ? n : null;
}

// A DOMException thrown by the page reaches C# as an error whose message names it, which the C# side turns into a DomException (DOM §2.1).
// Any other Error keeps its name, message and the page's stack text (owr-err:<name>:<message length>:<message><stack>), so C# can map TypeError and
// RangeError to their .NET exceptions and a failure awaited from C# shows the page's frames beside the .NET ones.
function convert(e) {
  if (e instanceof Error && String(e.message).startsWith('owr-')) return e;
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
  return n === a.length ? a : a.slice(0, n);
}

export function global(name) { return globalThis[name]; }
export function arrayOf(items) { return items; }
export function newObject() { return {}; }
function _construct(name, a) { return new globalThis[name](...trim(a)); }
function _get(o, n) { return o[n]; }
function _getStrings(o, n) { return Array.from(o[n]); }
function _getObjects(o, n) { return Array.from(o[n]); }
function _set(o, n, v) { o[n] = v; }
function _invoke(o, n, a) { return o[n](...trim(a)); }
function _invokeVoid(o, n, a) { o[n](...trim(a)); }
function _invokeStrings(o, n, a) { return Array.from(o[n](...trim(a))); }
function _invokeObjects(o, n, a) { return Array.from(o[n](...trim(a))); }
async function _invokeAsync(o, n, a) { return await o[n](...trim(a)); }
async function _invokeVoidAsync(o, n, a) { await o[n](...trim(a)); }
export function constructWith(c, a) { return new c(...trim(a)); }
export function isArray(v) { return Array.isArray(v); }
export function toAnyArray(v) { return Array.from(v); }
export function keys(o) { return Object.keys(o); }
export async function callAsync(f, a) { return await f(...a); }
export async function asTask(p) { return await p; }
export function call(f, a) { return f(...a); }

// A page function that calls back into C# with the id the C# side gave it. All its arguments cross, as one array, and the C# result comes back
// as the function's result (a promise when C# returned a task).
export function makeFunction(id) {
  return (...a) => dispatcher(id, a);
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

// The bytes a typed array, DataView or ArrayBuffer covers, as a plain array of numbers (a copy).
export function bytesOf(v) {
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
