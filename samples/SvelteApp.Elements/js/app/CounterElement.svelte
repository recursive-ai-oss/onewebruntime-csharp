<svelte:options
  customElement={{
    tag: 'owr-svelte-counter',
    shadow: 'open',
    props: {
      count: { attribute: 'count', reflect: true, type: 'Number' },
      step: { attribute: 'step', type: 'Number' },
      label: { attribute: 'label', type: 'String' },
    },
  }}
/>

<script>
  // The same idea as Counter, as a custom element: attributes in, a count-change event out, an exported method.
  let { count = 0, step = 1, label = 'Clicks' } = $props();
  const host = $host();

  function bump() {
    const old = count;
    count += step;
    host.dispatchEvent(new CustomEvent('count-change', { detail: count, bubbles: true, composed: true }));
    return old;
  }

  export function reset() {
    count = 0;
  }
</script>

<div class="box"><span class="label">{label}</span> <output>{count}</output> <button type="button" onclick={bump}>+{step}</button></div>

<style>
  .box { display: flex; gap: 8px; align-items: center; padding: 4px 8px; border: 1px solid #a1a1aa; background: #ffffff; }
  button { height: 24px; padding: 0 8px; border: 1px solid #d4d4d8; border-radius: 4px; background: #f4f4f5; font-size: 12px; }
</style>
