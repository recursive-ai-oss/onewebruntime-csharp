// Runs before the page's own scripts. Shadow roots are made serializable so the page's DOM can be written as markup with declarative
// shadow roots, and what script gives an element through ElementInternals and constructed style sheets is recorded so it can be written
// back as attributes and <style> elements before serialization (markup is all a reader of the capture sees).
(() => {
  window.__internals = [];
  const attachInternals = HTMLElement.prototype.attachInternals;
  HTMLElement.prototype.attachInternals = function () {
    const i = attachInternals.call(this);
    window.__internals.push([this, i]);
    return i;
  };
  window.__roots = [];
  const attach = Element.prototype.attachShadow;
  Element.prototype.attachShadow = function (init) {
    const root = attach.call(this, Object.assign({}, init, { serializable: true }));
    window.__roots.push(root);
    return root;
  };
  // A constructed sheet's text as the page gave it: reading rules back re-serializes shorthands that contain var().
  const texts = new WeakMap();
  window.__sheetText = texts;
  const replaceSync = CSSStyleSheet.prototype.replaceSync;
  CSSStyleSheet.prototype.replaceSync = function (text) { texts.set(this, String(text)); return replaceSync.call(this, text); };
  const replace = CSSStyleSheet.prototype.replace;
  CSSStyleSheet.prototype.replace = function (text) { texts.set(this, String(text)); return replace.call(this, text); };
  for (const m of ["insertRule", "deleteRule"]) {
    const orig = CSSStyleSheet.prototype[m];
    CSSStyleSheet.prototype[m] = function (...a) { texts.delete(this); return orig.apply(this, a); };
  }
})();
