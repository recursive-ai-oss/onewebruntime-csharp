// The facts compared between the two engines, as one JSON string: every element's box and main computed values, keyed by
// its path from the root (open shadow roots included), and the words of the rendered text. Only long-standing DOM and
// CSSOM members are used, so that a gap elsewhere in an engine does not stop the measurement.
(function () {
  var MAX_ELEMENTS = 6000, MAX_WORDS = 40000, MAX_DEPTH = 200;
  var properties = ["display", "position", "float", "width", "height", "marginTop", "marginLeft", "paddingTop", "paddingLeft",
    "borderTopWidth", "boxSizing", "fontFamily", "fontSize", "fontWeight", "lineHeight", "flexDirection", "flexGrow", "gridTemplateColumns",
    "overflowX", "visibility", "whiteSpace", "textAlign", "color", "backgroundColor", "transform", "maxWidth", "minHeight"];
  var elements = [], words = [], failures = [];

  function addText(text) {
    var parts = text.split(/\s+/);
    for (var i = 0; i < parts.length && words.length < MAX_WORDS; i++) {
      if (parts[i]) { words.push(parts[i].slice(0, 80)); }
    }
  }

  // The settled page is compared: headless Chrome starts an animation only when a frame is rendered, so one begun late in the load is
  // caught at its first moment, by when the engine has run it out. Endless ones refuse to finish and stay as they are.
  var animations = document.getAnimations ? document.getAnimations() : [];
  for (var a = 0; a < animations.length; a++) {
    try { animations[a].finish(); } catch (e) { }
  }

  function visit(element, path, depth) {
    if (elements.length >= MAX_ELEMENTS || depth > MAX_DEPTH) { return; }
    var tag = element.localName;
    if (tag === "script" || tag === "style" || tag === "noscript" || tag === "template" || tag === "head") { return; }
    var rect = null, style = null, values = [], rendered = false, visible = false;
    try {
      rect = element.getBoundingClientRect();
      style = getComputedStyle(element);
      for (var p = 0; p < properties.length; p++) { values.push(String(style[properties[p]]).slice(0, 120)); }
      rendered = element.getClientRects().length > 0;
      visible = style.visibility !== "hidden" && style.visibility !== "collapse";
    } catch (e) {
      if (failures.length < 5) { failures.push(tag + ": " + String(e && e.message || e)); }
    }
    var ownText = false;
    for (var t = element.firstChild; t; t = t.nextSibling) {
      if (t.nodeType === 3 && /\S/.test(t.data)) {
        ownText = true;
        if (rendered && visible && !(tag === "details" && !element.hasAttribute("open"))) { addText(t.data); }
      }
    }
    var className = element.getAttribute("class");
    elements.push({
      path: path,
      name: tag + (element.id ? "#" + element.id : "") + (className ? "." + className.trim().split(/\s+/).slice(0, 4).join(".") : ""),
      rect: rect && rendered ? [Math.round(rect.left * 100) / 100, Math.round((rect.top + scrollY) * 100) / 100, Math.round(rect.width * 100) / 100, Math.round(rect.height * 100) / 100] : null,
      text: ownText,
      style: values
    });
    var root = element.shadowRoot;
    if (root) { children(root, path + "/#", depth + 1); }
    children(element, path, depth + 1);
  }

  function children(parent, path, depth) {
    var counts = Object.create(null);
    // The content of a closed details element is not rendered, though an engine may still give it boxes.
    var closed = parent.localName === "details" && !parent.hasAttribute("open");
    for (var c = parent.firstElementChild; c; c = c.nextElementSibling) {
      var n = counts[c.localName] = (counts[c.localName] || 0) + 1;
      if (closed && c.localName !== "summary") { continue; }
      visit(c, path + "/" + c.localName + ":" + n, depth);
    }
  }

  var root = document.documentElement;
  if (root) { visit(root, root.localName, 0); }
  return JSON.stringify({
    title: String(document.title).slice(0, 200),
    height: root ? root.scrollHeight : 0,
    properties: properties,
    elements: elements,
    words: words,
    factErrors: failures
  });
})()
