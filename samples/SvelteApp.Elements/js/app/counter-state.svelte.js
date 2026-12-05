// A module that uses runes outside a component: props an outside caller keeps hold of and changes.
// Svelte reads a component's props reactively only when they are a $state object, so C# creates its props here and assigns to them later.

/** Creates the reactive props of a Counter. */
export function createCounterProps(initial) {
  const props = $state({ label: "Count", start: 0, step: 1, onchange: undefined, ...initial });
  return props;
}
