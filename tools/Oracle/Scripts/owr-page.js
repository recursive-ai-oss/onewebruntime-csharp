// Page-side support for oracle traces. The same file is injected into Chrome and into our engine before any page
// script runs, so both sides observe through identical code.
(() => {
  if (window.__owr) return;
  const nativeTimeout = window.setTimeout.bind(window);
  const state = { log: [], errors: [] };

  // Optional virtual clock (trace field "clock": "virtual"): timers, animation frames, Date.now and performance.now
  // move only when a trace says so, in the order their due times and registration order give.
  if (window.__owrVirtual) {
    let now = 0, seq = 0;
    const base = 1700000000000;
    const timers = [];
    const add = (fn, at, args, interval, raf) => { const id = ++seq; timers.push({ id, at, seq: id, fn, args, interval, raf }); return id; };
    const clamp = (d) => Math.max(0, Number(d) || 0);
    window.setTimeout = (fn, d, ...a) => add(fn, now + clamp(d), a, -1, false);
    window.setInterval = (fn, d, ...a) => add(fn, now + Math.max(1, clamp(d)), a, Math.max(1, clamp(d)), false);
    window.clearTimeout = window.clearInterval = (id) => { const i = timers.findIndex(t => t.id === id); if (i >= 0) timers.splice(i, 1); };
    window.requestAnimationFrame = (fn) => add(fn, (Math.floor(now / 16) + 1) * 16, [], -1, true);
    window.cancelAnimationFrame = window.clearTimeout;
    performance.now = () => now;
    Date.now = () => base + now;
    state.advance = async (ms) => {
      const target = now + ms;
      for (;;) {
        let best = -1;
        for (let i = 0; i < timers.length; i++) {
          const t = timers[i];
          if (t.at <= target && (best < 0 || t.at < timers[best].at || (t.at === timers[best].at && t.seq < timers[best].seq))) best = i;
        }
        if (best < 0) break;
        const t = timers[best];
        now = t.at;
        if (t.interval > 0) { t.at += t.interval; t.seq = ++seq; } else timers.splice(best, 1);
        try { t.fn(...(t.raf ? [now] : t.args)); } catch (e) { nativeTimeout(() => { throw e; }); }
        await new Promise(r => nativeTimeout(r, 0));
      }
      now = target;
      await new Promise(r => nativeTimeout(r, 0));
    };
  }

  const describe = (n) => {
    if (n === window) return 'window';
    if (n === null || n === undefined) return null;
    if (n.nodeType === 9) return '#document';
    if (n.nodeType === 11) return n.host ? '#shadow-root' : '#fragment';
    if (n.nodeType === 3) return '#text';
    if (n.nodeType === 1) return n.localName + (n.id ? '#' + n.id : '');
    return String(n);
  };

  // Records the events of the given types that reach `target`, with the data that shows ordering, retargeting and
  // default handling. Timestamps are left out on purpose: logs must be identical from run to run.
  window.owrRecord = (target, types, options) => {
    const capture = !!(options && options.capture);
    const label = options && options.label ? options.label : null;
    for (const type of types) {
      target.addEventListener(type, (e) => {
        const entry = { type: e.type, target: describe(e.target), currentTarget: describe(e.currentTarget), phase: e.eventPhase,
          path: e.composedPath().map(describe), defaultPrevented: e.defaultPrevented, trusted: e.isTrusted, composed: e.composed, bubbles: e.bubbles };
        if (label) entry.label = label;
        if ('clientX' in e) { entry.x = e.clientX; entry.y = e.clientY; entry.button = e.button; entry.buttons = e.buttons; }
        if ('key' in e) { entry.key = e.key; entry.code = e.code; }
        if ('deltaY' in e) { entry.deltaX = e.deltaX; entry.deltaY = e.deltaY; }
        if ('data' in e && e.data !== null && e.data !== undefined) entry.data = e.data;
        state.log.push(entry);
      }, capture);
    }
  };
  // A free-form entry from the page's own code.
  window.owrLog = (kind, detail) => { state.log.push({ kind: String(kind), detail: detail === undefined ? null : detail }); };

  window.addEventListener('error', (e) => { state.errors.push('error: ' + e.message); });
  window.addEventListener('unhandledrejection', (e) => { state.errors.push('unhandledrejection: ' + String(e.reason)); });
  const nativeError = console.error.bind(console);
  console.error = (...a) => { state.errors.push('console.error: ' + a.map(String).join(' ')); nativeError(...a); };

  // `a >>> b` finds b inside the open shadow root of the first match of a.
  const find = (target) => {
    let root = document, el = null;
    const parts = String(target).split('>>>').map(s => s.trim());
    for (let i = 0; i < parts.length; i++) {
      el = root.querySelector(parts[i]);
      if (!el) throw new Error('no element for "' + parts[i] + '" in target "' + target + '"');
      if (i < parts.length - 1) {
        if (!el.shadowRoot) throw new Error('"' + parts[i] + '" has no open shadow root in target "' + target + '"');
        root = el.shadowRoot;
      }
    }
    return el;
  };

  const round = (v) => Math.round(v * 1000) / 1000;
  const serialize = (node, depth, out) => {
    const pad = '  '.repeat(depth);
    if (node.nodeType === 1) {
      let s = pad + '<' + node.localName;
      for (const a of node.attributes) s += ' ' + a.name + '="' + a.value.replace(/"/g, '&quot;') + '"';
      out.push(s + '>');
      if (node.shadowRoot) {
        out.push(pad + '  #shadow-root (' + node.shadowRoot.mode + ')');
        for (const c of node.shadowRoot.childNodes) serialize(c, depth + 2, out);
      }
      if (node.localName === 'script') return;
      const kids = node.localName === 'template' ? node.content.childNodes : node.childNodes;
      for (const c of kids) serialize(c, depth + 1, out);
    } else if (node.nodeType === 3) {
      if (node.data.trim() !== '') out.push(pad + '"' + node.data.replace(/\s+/g, ' ').trim() + '"');
    } else if (node.nodeType === 8) {
      out.push(pad + '<!--' + node.data + '-->');
    }
  };

  window.__owr = {
    get virtual() { return !!window.__owrVirtual; },
    advance: (ms) => state.advance ? state.advance(ms) : Promise.reject(new Error('trace clock is not virtual')),
    settle: () => new Promise(r => nativeTimeout(r, 0)),
    // Centre of the element's border box in viewport CSS pixels, for pointer steps.
    point: (target) => {
      const r = find(target).getBoundingClientRect();
      return { x: round(r.left + r.width / 2), y: round(r.top + r.height / 2) };
    },
    focus: (target) => { find(target).focus(); return true; },
    observe: (spec) => {
      const out = {};
      if (spec.dom) { const lines = []; serialize(document.documentElement, 0, lines); out.dom = lines; }
      if (spec.events) out.events = state.log.splice(0);
      if (spec.styles) {
        out.styles = {};
        for (const s of spec.styles) {
          const cs = getComputedStyle(find(s.target));
          const o = {};
          for (const p of s.props) o[p] = cs.getPropertyValue(p);
          out.styles[s.target] = o;
        }
      }
      if (spec.rects) {
        out.rects = {};
        for (const t of spec.rects) {
          const r = find(t).getBoundingClientRect();
          out.rects[t] = { x: round(r.x), y: round(r.y), width: round(r.width), height: round(r.height) };
        }
      }
      if (spec.errors !== false) out.errors = state.errors.splice(0);
      return out;
    },
  };
})();
