// Runs inside the build's script engine: the thin layer between the build step and svelte/compiler.
// Every function takes and returns JSON text so nothing but strings crosses into C#.
import { compile, compileModule, parse } from 'svelte/compiler';

function failure(e) {
  return JSON.stringify({
    error: {
      code: e && e.code ? String(e.code) : 'compile_error',
      message: e && e.message ? String(e.message) : String(e),
      line: e && e.start ? e.start.line : 0,
      column: e && e.start ? e.start.column : 0,
    },
  });
}

function warnings(list) {
  return list.map((w) => ({ code: String(w.code), message: String(w.message).split('\n')[0], line: w.start ? w.start.line : 0 }));
}

globalThis.__owrCompile = (source, optionsJson) => {
  try {
    const o = JSON.parse(optionsJson);
    const isModule = o.module;
    delete o.module;
    const r = isModule ? compileModule(source, o) : compile(source, o);
    return JSON.stringify({ code: r.js.code, warnings: warnings(r.warnings) });
  } catch (e) {
    return failure(e);
  }
};

// Describes a component compiled as a custom element in the Custom Elements Manifest format (what its `<svelte:options customElement>`,
// its `$props()` and its exported functions say), because the compiler does not write a manifest.
globalThis.__owrDescribe = (source, name) => {
  try {
    const ast = parse(source, { modern: true });
    const ce = ast.options && ast.options.customElement;
    const cfg = ce && typeof ce === 'object' ? ce : {};
    const props = cfg.props || {};
    const members = [];
    const attributes = [];
    const seen = new Set();
    const typeOf = (init, cfgp) => {
      if (cfgp && cfgp.type) {
        const t = { String: 'string', Number: 'number', Boolean: 'boolean', Array: 'unknown[]', Object: 'object' }[cfgp.type];
        if (t) return t;
      }
      if (init && init.type === 'Literal') {
        return typeof init.value === 'number' ? 'number' : typeof init.value === 'boolean' ? 'boolean' : typeof init.value === 'string' ? 'string' : 'unknown';
      }
      return 'unknown';
    };
    const addField = (n, type) => {
      if (seen.has(n)) return;
      seen.add(n);
      const f = { kind: 'field', name: n, type: { text: type } };
      const cfgp = props[n] || {};
      const attr = cfgp.attribute === undefined ? n.toLowerCase() : cfgp.attribute;
      if (attr) {
        f.attribute = attr;
        attributes.push({ name: attr, fieldName: n, type: { text: type } });
      }
      if (cfgp.reflect) f.reflects = true;
      members.push(f);
    };
    const body = ast.instance ? ast.instance.content.body : [];
    for (const st of body) {
      if (st.type === 'VariableDeclaration') {
        for (const d of st.declarations) {
          if (d.init && d.init.type === 'CallExpression' && d.init.callee.name === '$props' && d.id.type === 'ObjectPattern') {
            for (const p of d.id.properties) {
              if (p.type !== 'Property' || p.key.type !== 'Identifier') continue;
              let init = p.value.type === 'AssignmentPattern' ? p.value.right : null;
              if (init && init.type === 'CallExpression' && init.callee.name === '$bindable') {
                init = init.arguments[0] || null;
              }
              // A property with no default whose name looks like a handler (`onchange`) is a callback prop, not an attribute.
              if (/^on[a-z]/.test(p.key.name) && !init) continue;
              addField(p.key.name, typeOf(init, props[p.key.name]));
            }
          }
        }
      } else if (st.type === 'ExportNamedDeclaration' && st.declaration && st.declaration.type === 'FunctionDeclaration') {
        const d = st.declaration;
        members.push({
          kind: 'method',
          name: d.id.name,
          parameters: d.params.filter((x) => x.type === 'Identifier').map((x) => ({ name: x.name, type: { text: 'unknown' } })),
          return: { type: { text: 'unknown' } },
        });
      }
    }
    for (const n of Object.keys(props)) addField(n, typeOf(null, props[n]));
    const events = [];
    // `new CustomEvent('name', { detail: x })`: the detail is typed when x is a property of the component.
    const re = /new\s+CustomEvent\(\s*(['"`])([^'"`$]+)\1(?:\s*,\s*\{[^}]*?detail\s*:\s*([A-Za-z_$][\w$]*))?/g;
    let m;
    while ((m = re.exec(source))) {
      if (events.some((e) => e.name === m[2])) continue;
      const field = m[3] ? members.find((x) => x.kind === 'field' && x.name === m[3]) : null;
      events.push({ name: m[2], type: { text: 'CustomEvent<' + (field ? field.type.text : 'unknown') + '>' } });
    }
    return JSON.stringify({
      tag: cfg.tag || null,
      declaration: { kind: 'class', name, tagName: cfg.tag || undefined, customElement: true, attributes, members, events },
    });
  } catch (e) {
    return failure(e);
  }
};
