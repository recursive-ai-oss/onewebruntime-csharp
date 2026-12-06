// Input for the corpus tests in the browser. A OneApp window is driven through its own input injector; here the same steps are events dispatched
// in the page, in the order a pointer or keyboard produces them (UI Events, Pointer Events), plus the default actions a dispatched event does not
// run by itself (focus on press, text insertion, implicit form submission). Everything is a plain function on window so the C# driver calls it
// through the proxy runtime.
(function () {
  const frame = () => new Promise((resolve) => requestAnimationFrame(() => setTimeout(resolve, 0)));

  // The element at a point, looking into open shadow roots the way a user's pointer lands on the innermost box.
  function deepElementFromPoint(x, y) {
    let el = document.elementFromPoint(x, y);
    while (el && el.shadowRoot) {
      const inner = el.shadowRoot.elementFromPoint(x, y);
      if (!inner || inner === el) break;
      el = inner;
    }
    return el;
  }

  function centre(el) {
    const r = el.getBoundingClientRect();
    return { x: r.left + r.width / 2, y: r.top + r.height / 2 };
  }

  const FOCUSABLE = 'input,textarea,select,button,a[href],summary,[tabindex],[contenteditable=""],[contenteditable="true"]';

  function focusTarget(el) {
    for (let n = el; n; n = n.parentNode || n.host) {
      if (n.nodeType === 1 && n.matches(FOCUSABLE) && !n.matches('[tabindex="-1"]:not(input,textarea,select,button)')) return n;
    }
    return null;
  }

  function activeDeep() {
    let a = document.activeElement;
    while (a && a.shadowRoot && a.shadowRoot.activeElement) a = a.shadowRoot.activeElement;
    return a && a !== document.body ? a : document.body;
  }

  // A short account of what each input did, for a failure's log: what was pressed or clicked and what had focus afterwards.
  const describe = (el) => (el ? el.localName + (el.id ? '#' + el.id : '') : 'none');
  window.__owrTrace = [];
  function trace(what, el) {
    window.__owrTrace.push(what + (el ? ' on ' + describe(el) : '') + ' -> focus ' + describe(activeDeep()));
    if (window.__owrTrace.length > 40) window.__owrTrace.shift();
  }

  function mouse(type, el, x, y, buttons, extra) {
    el.dispatchEvent(new MouseEvent(type, Object.assign({ bubbles: true, cancelable: true, composed: true, view: window, clientX: x, clientY: y, button: 0, buttons }, extra)));
  }

  function pointer(type, el, x, y, buttons, extra) {
    el.dispatchEvent(new PointerEvent(type, Object.assign({
      bubbles: type !== 'pointerenter' && type !== 'pointerleave', cancelable: type !== 'pointerenter' && type !== 'pointerleave', composed: true, view: window,
      clientX: x, clientY: y, button: type === 'pointermove' ? -1 : 0, buttons, pointerId: 1, pointerType: 'mouse', isPrimary: true,
    }, extra)));
  }

  let hovered = null;
  let pointerX = 0;
  let pointerY = 0;

  // Pointer moved to (x, y): leave events for the old element, enter and move events for the new one.
  function moveTo(x, y, buttons) {
    pointerX = x;
    pointerY = y;
    const el = deepElementFromPoint(x, y) || document.body;
    if (el !== hovered) {
      if (hovered) { pointer('pointerout', hovered, x, y, buttons); mouse('mouseout', hovered, x, y, buttons); }
      pointer('pointerover', el, x, y, buttons); mouse('mouseover', el, x, y, buttons);
      hovered = el;
    }
    pointer('pointermove', el, x, y, buttons); mouse('mousemove', el, x, y, buttons);
    return el;
  }

  // A text control commits an edit with a change event when focus leaves it or Enter submits its form (HTML, the change event of input elements). The edit
  // was made with an editing command, so the page's change handlers are told here, before focus moves; a change the browser fires itself for the same
  // value afterwards is dropped so a handler hears it once.
  const isTextControl = (el) => el instanceof HTMLTextAreaElement || (el instanceof HTMLInputElement && !['checkbox', 'radio', 'button', 'submit', 'reset', 'file', 'range', 'color', 'hidden', 'image'].includes(el.type));
  document.addEventListener('focusin', (e) => { if (isTextControl(e.target)) e.target.__owrCommitted = e.target.value; }, true);
  window.addEventListener('change', (e) => {
    if (!isTextControl(e.target)) return;
    if (e.isTrusted && e.target.__owrCommitted === e.target.value) e.stopImmediatePropagation();
    else e.target.__owrCommitted = e.target.value;
  }, true);
  function commitEdit(el) {
    if (isTextControl(el) && el.__owrCommitted !== undefined && el.__owrCommitted !== el.value) el.dispatchEvent(new Event('change', { bubbles: true }));
  }

  function press(el, x, y) {
    pointer('pointerdown', el, x, y, 1); mouse('mousedown', el, x, y, 1);
    // The default action of a primary press (UI Events): the nearest focusable ancestor takes focus, or focus leaves the page's controls.
    const f = focusTarget(el);
    if (f !== activeDeep()) commitEdit(activeDeep());
    if (f) f.focus(); else if (document.activeElement && document.activeElement !== document.body) activeDeep().blur();
  }

  // Releasing the primary button at (x, y). The pointer is where it was pressed, but the page may have changed under it since (a field that lost focus
  // can show an error and move what follows), so the release lands on whatever is there now, and the click goes to the nearest inclusive ancestor
  // the press and the release share (UI Events, click: the common ancestor), which is what a user's click does.
  function release(pressed, x, y, click) {
    const el = deepElementFromPoint(x, y) || pressed;
    pointer('pointerup', el, x, y, 0); mouse('mouseup', el, x, y, 0);
    if (!click) return;
    let common = el;
    const path = new Set();
    for (let n = pressed; n; n = n.parentNode || n.host) path.add(n);
    while (common && !path.has(common)) common = common.parentNode || common.host;
    if (common && common.nodeType === 1) mouse('click', common, x, y, 0, { detail: 1 });
  }

  // The task a user's hold of the button takes: the page's own work after the press (focus changes, framework updates) happens before the release.
  const hold = () => new Promise((resolve) => setTimeout(resolve, 0));

  // With the runner's input pipeline the pointer is the browser's own too (Input.dispatchMouseEvent at page coordinates): trusted pointer and mouse events, hover
  // state, focus on press, label and checkbox activation, caret placement, drag selection and scrolling by the wheel are the browser's, not emulated.
  const mouseStep = (type, x, y, extra) => ({ cmd: 'Input.dispatchMouseEvent', params: Object.assign({ type, x, y, button: 'none', buttons: 0, modifiers: 0, pointerType: 'mouse' }, extra) });
  const pressStep = (x, y) => mouseStep('mousePressed', x, y, { button: 'left', buttons: 1, clickCount: 1 });
  const releaseStep = (x, y) => mouseStep('mouseReleased', x, y, { button: 'left', buttons: 0, clickCount: 1 });
  const nativeClickSteps = (x, y) => [mouseStep('mouseMoved', x, y, {}), pressStep(x, y), releaseStep(x, y)];

  window.__owrFrame = frame;

  window.__owrMoveTo = async (x, y) => {
    if (window.__owrInputChannel) { await nativeInput([mouseStep('mouseMoved', x, y, {})]); await frame(); return; }
    moveTo(x, y, 0);
    await frame();
  };

  window.__owrHover = async (el) => {
    const c = centre(el);
    if (window.__owrInputChannel) { await nativeInput([mouseStep('mouseMoved', c.x, c.y, {})]); await frame(); return; }
    moveTo(c.x, c.y, 0);
    await frame();
  };

  // A click on an element: the element itself is the target when it is where the pointer lands, so a click on a host with a shadow tree gets the host.
  window.__owrClick = async (el) => {
    el.scrollIntoView({ block: 'nearest', inline: 'nearest' });
    const c = centre(el);
    if (window.__owrInputChannel) {
      await nativeInput(nativeClickSteps(c.x, c.y));
      await frame();
      trace('click', deepElementFromPoint(c.x, c.y));
      return;
    }
    moveTo(c.x, c.y, 0);
    const landed = deepElementFromPoint(c.x, c.y);
    const target = landed && (el.contains(landed) || (el.shadowRoot && el.shadowRoot.contains(landed)) || el === landed) ? landed : el;
    press(target, c.x, c.y);
    await hold();
    release(target, c.x, c.y, true);
    await frame();
    trace('click', target);
  };

  window.__owrClickAt = async (x, y) => {
    if (window.__owrInputChannel) {
      await nativeInput(nativeClickSteps(x, y));
      await frame();
      const hit = deepElementFromPoint(x, y);
      trace('click at ' + Math.round(x) + ',' + Math.round(y) + ' (scrollY ' + Math.round(window.scrollY) + ', box top ' + Math.round(hit ? hit.getBoundingClientRect().top : -1) + ', text "' + (hit && hit.textContent || '').slice(0, 24) + '")', hit);
      return;
    }
    const el = moveTo(x, y, 0);
    press(el, x, y);
    await hold();
    release(el, x, y, true);
    await frame();
    trace('click at ' + Math.round(x) + ',' + Math.round(y) + ' (scrollY ' + Math.round(window.scrollY) + ', box top ' + Math.round(el.getBoundingClientRect().top) + ', text "' + (el.textContent || '').slice(0, 24) + '")', el);
  };

  // The nearest ancestor that can scroll in the wheel's direction (CSSOM View: a scrolling box, overflow auto or scroll, whose content is larger than it).
  function scrollableFor(el, dx, dy) {
    for (let n = el; n; n = n.parentNode || n.host) {
      if (n.nodeType !== 1) continue;
      const style = getComputedStyle(n);
      const canY = dy !== 0 && /auto|scroll/.test(style.overflowY) && n.scrollHeight > n.clientHeight && (dy < 0 ? n.scrollTop > 0 : n.scrollTop + n.clientHeight < n.scrollHeight);
      const canX = dx !== 0 && /auto|scroll/.test(style.overflowX) && n.scrollWidth > n.clientWidth && (dx < 0 ? n.scrollLeft > 0 : n.scrollLeft + n.clientWidth < n.scrollWidth);
      if (canY || canX) return n;
    }
    const root = document.scrollingElement;
    return root && (dy !== 0 ? root.scrollHeight > root.clientHeight : root.scrollWidth > root.clientWidth) ? root : null;
  }

  // A wheel turn: the event, then its default action, which scrolls the nearest scrollable ancestor unless a handler cancelled it.
  window.__owrWheel = async (x, y, notches) => {
    if (window.__owrInputChannel) {
      await nativeInput([mouseStep('mouseMoved', x, y, {}), mouseStep('mouseWheel', x, y, { deltaX: 0, deltaY: notches * 48 })]);
      await frame();
      trace('wheel ' + notches + ' at ' + Math.round(x) + ',' + Math.round(y), deepElementFromPoint(x, y));
      return;
    }
    const el = moveTo(x, y, 0);
    const event = new WheelEvent('wheel', { bubbles: true, cancelable: true, composed: true, view: window, clientX: x, clientY: y, deltaY: notches * 48, deltaMode: 0 });
    el.dispatchEvent(event);
    if (!event.defaultPrevented) {
      const box = scrollableFor(el, 0, event.deltaY);
      if (box) box.scrollTop += event.deltaY;
    }
    await frame();
  };

  window.__owrDrag = async (fx, fy, tx, ty) => {
    if (window.__owrInputChannel) {
      const steps = [mouseStep('mouseMoved', fx, fy, {}), pressStep(fx, fy)];
      for (let i = 1; i <= 4; i++) steps.push(mouseStep('mouseMoved', fx + ((tx - fx) * i) / 4, fy + ((ty - fy) * i) / 4, { button: 'left', buttons: 1 }));
      steps.push(releaseStep(tx, ty));
      await nativeInput(steps);
      await frame();
      trace('drag to ' + Math.round(tx) + ',' + Math.round(ty), deepElementFromPoint(tx, ty));
      return;
    }
    let el = moveTo(fx, fy, 0);
    press(el, fx, fy);
    for (let i = 1; i <= 4; i++) {
      el = moveTo(fx + ((tx - fx) * i) / 4, fy + ((ty - fy) * i) / 4, 1);
    }
    release(el, tx, ty, false);
    await frame();
  };

  // Real key events, when the runner offers the browser's input pipeline (window.__owrInputChannel): the page queues them and waits until they are sent.
  let inputId = 0;
  function nativeInput(steps) {
    const id = ++inputId;
    window.__owrInputQueue.push({ id, steps });
    return new Promise((resolve) => {
      const timer = setInterval(() => { if (window.__owrInputDone >= id) { clearInterval(timer); resolve(); } }, 4);
    });
  }

  const key = (type, params) => ({ cmd: 'Input.dispatchKeyEvent', params: Object.assign({ type }, params) });

  // The key events of one typed character: keyDown with its text (which also inserts it), then keyUp. A character outside ASCII is inserted as text.
  function charEvents(ch) {
    if (ch.charCodeAt(0) > 126 || ch === '\n') return [{ cmd: 'Input.insertText', params: { text: ch } }];
    const upper = ch.toUpperCase();
    const isLetter = /^[a-zA-Z]$/.test(ch);
    const isDigit = /^[0-9]$/.test(ch);
    const code = isLetter ? 'Key' + upper : isDigit ? 'Digit' + ch : ch === ' ' ? 'Space' : '';
    const vk = isLetter || isDigit ? upper.charCodeAt(0) : ch === ' ' ? 32 : ch.charCodeAt(0);
    const base = { key: ch, code, windowsVirtualKeyCode: vk, nativeVirtualKeyCode: vk };
    return [key('keyDown', Object.assign({ text: ch, unmodifiedText: ch, modifiers: isLetter && ch !== ch.toLowerCase() ? 8 : 0 }, base)), key('keyUp', base)];
  }

  // Text typed into the focused element: with the runner's input pipeline, the key presses of a keyboard (keydown, beforeinput, input and keyup per character);
  // without it, the editing command a keyboard's text input runs, which fires beforeinput and input.
  window.__owrType = async (text) => {
    if (window.__owrInputChannel) {
      await nativeInput(Array.from(text).flatMap(charEvents));
      await frame();
      trace('type "' + text + '"', activeDeep());
      return;
    }
    const el = activeDeep();
    if (!document.execCommand('insertText', false, text) && (el instanceof HTMLInputElement || el instanceof HTMLTextAreaElement)) {
      const proto = el instanceof HTMLInputElement ? HTMLInputElement.prototype : HTMLTextAreaElement.prototype;
      const start = el.selectionStart ?? el.value.length;
      const end = el.selectionEnd ?? start;
      Object.getOwnPropertyDescriptor(proto, 'value').set.call(el, el.value.slice(0, start) + text + el.value.slice(end));
      el.setSelectionRange(start + text.length, start + text.length);
      el.dispatchEvent(new InputEvent('input', { bubbles: true, composed: true, data: text, inputType: 'insertText' }));
    }
    await frame();
  };

  const CODES = { Enter: 'Enter', Tab: 'Tab', Escape: 'Escape', Backspace: 'Backspace', Delete: 'Delete', ArrowLeft: 'ArrowLeft', ArrowRight: 'ArrowRight', ArrowUp: 'ArrowUp', ArrowDown: 'ArrowDown', Home: 'Home', End: 'End', ' ': 'Space' };

  function focusables() {
    return Array.from(document.querySelectorAll(FOCUSABLE)).filter((e) => !e.disabled && e.tabIndex >= 0 && e.getClientRects().length > 0);
  }

  const KEY_CODES = {
    Enter: [13, 'Enter'], Tab: [9, 'Tab'], Escape: [27, 'Escape'], Backspace: [8, 'Backspace'], Delete: [46, 'Delete'], ArrowLeft: [37, 'ArrowLeft'],
    ArrowUp: [38, 'ArrowUp'], ArrowRight: [39, 'ArrowRight'], ArrowDown: [40, 'ArrowDown'], Home: [36, 'Home'], End: [35, 'End'], PageUp: [33, 'PageUp'],
    PageDown: [34, 'PageDown'], ' ': [32, 'Space'],
  };

  // The key events of one press of a named key or a character with modifiers held (CDP modifier bits: Alt 1, Control 2, Meta 4, Shift 8): keyDown and keyUp, the
  // keyDown carrying text only for what types a character (Enter, Space, a character with no Control, Alt or Meta held).
  function keyPressEvents(name, mods) {
    const modifiers = (mods.has('Alt') ? 1 : 0) | (mods.has('Control') ? 2 : 0) | (mods.has('Meta') ? 4 : 0) | (mods.has('Shift') ? 8 : 0);
    const named = KEY_CODES[name];
    const isLetter = /^[a-zA-Z]$/.test(name);
    const isDigit = /^[0-9]$/.test(name);
    const vk = named ? named[0] : isLetter || isDigit ? name.toUpperCase().charCodeAt(0) : name.charCodeAt(0);
    const code = named ? named[1] : isLetter ? 'Key' + name.toUpperCase() : isDigit ? 'Digit' + name : '';
    const base = { key: name, code, windowsVirtualKeyCode: vk, nativeVirtualKeyCode: vk, modifiers };
    const types = (name.length === 1 || name === 'Enter') && !(modifiers & 7);
    const text = name === 'Enter' ? '\r' : name;
    const down = types ? key('keyDown', Object.assign({ text, unmodifiedText: text }, base)) : key('rawKeyDown', base);
    return [down, key('keyUp', base)];
  }

  // A key press: keydown, then the default actions a page's controls take when nothing cancelled it, then keyup.
  window.__owrPress = async (key, mods) => {
    const el = activeDeep();
    const m = new Set(mods);
    // With the runner's input pipeline every key is the browser's own: the page's handlers, the browser's default actions (focus moves, activation, implicit
    // submission, a dialog's close request, editing commands) and the change events all run as for a user's keyboard.
    if (window.__owrInputChannel) {
      await nativeInput(keyPressEvents(key, m));
      await frame();
      trace('key ' + key + (m.size ? ' +' + Array.from(m).join('+') : ''), el);
      return;
    }
    const init = {
      key, code: CODES[key] || (key.length === 1 ? 'Key' + key.toUpperCase() : key), bubbles: true, cancelable: true, composed: true, view: window,
      ctrlKey: m.has('Control'), shiftKey: m.has('Shift'), altKey: m.has('Alt'), metaKey: m.has('Meta'),
    };
    const down = new KeyboardEvent('keydown', init);
    el.dispatchEvent(down);
    if (!down.defaultPrevented) defaultAction(el, key, m);
    el.dispatchEvent(new KeyboardEvent('keyup', init));
    await frame();
  };

  function defaultAction(el, key, m) {
    const text = el instanceof HTMLInputElement || el instanceof HTMLTextAreaElement;
    const editable = text || el.isContentEditable;
    if (m.has('Control') || m.has('Meta')) {
      if (editable && key === 'z') document.execCommand(m.has('Shift') ? 'redo' : 'undo');
      else if (editable && key === 'y') document.execCommand('redo');
      return;
    }
    switch (key) {
      case 'Enter':
        if (el instanceof HTMLTextAreaElement || (el.isContentEditable && !text)) document.execCommand('insertParagraph');
        else if (el instanceof HTMLInputElement && el.form && !['checkbox', 'radio', 'button', 'submit', 'reset'].includes(el.type)) {
          commitEdit(el);
          const submit = el.form.querySelector('button[type=submit],button:not([type]),input[type=submit]');
          if (submit) submit.click(); else if (el.form.querySelectorAll('input:not([type=hidden])').length === 1) el.form.requestSubmit();
        } else if (el instanceof HTMLButtonElement || el instanceof HTMLAnchorElement || (el instanceof HTMLInputElement && ['button', 'submit', 'reset', 'checkbox', 'radio'].includes(el.type))) el.click();
        break;
      case ' ':
        if (el instanceof HTMLButtonElement || (el instanceof HTMLInputElement && ['button', 'submit', 'reset', 'checkbox', 'radio'].includes(el.type))) el.click();
        else if (editable) document.execCommand('insertText', false, ' ');
        break;
      case 'Backspace': if (editable) document.execCommand('delete'); break;
      case 'Delete': if (editable) document.execCommand('forwardDelete'); break;
      case 'ArrowLeft': case 'ArrowRight': case 'Home': case 'End':
        if (editable) {
          const sel = getSelection();
          const unit = key === 'Home' || key === 'End' ? 'lineboundary' : 'character';
          sel.modify(m.has('Shift') ? 'extend' : 'move', key === 'ArrowLeft' || key === 'Home' ? 'backward' : 'forward', unit);
        }
        break;
      case 'Tab': {
        const list = focusables();
        const at = list.indexOf(el);
        const next = list[(at + (m.has('Shift') ? list.length - 1 : 1)) % list.length];
        if (next) { commitEdit(el); next.focus(); }
        break;
      }
      default: break;
    }
  }
})();
