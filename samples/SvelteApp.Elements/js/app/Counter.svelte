<script>
  // A counter C# mounts itself: the label, start value and step come from props, onchange is a callback prop, and a new start from outside resets it.
  let { label = 'Count', start = 0, step = 1, onchange } = $props();

  let value = $state(0);
  $effect(() => {
    value = start;
  });

  function increment() {
    value += step;
    onchange?.(value);
  }
</script>

<div class="counter" id="counter">
  <span class="counter-label">{label}</span>
  <output class="counter-value" id="counter-value">{value}</output>
  <button type="button" id="counter-inc" onclick={increment}>+{step}</button>
</div>

<style>
  .counter { display: flex; gap: 8px; align-items: center; }
  button { height: 24px; padding: 0 8px; border: 1px solid #d4d4d8; border-radius: 4px; background: #f4f4f5; font-size: 12px; }
</style>
