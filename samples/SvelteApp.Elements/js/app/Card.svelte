<script>
  // A box with a header snippet and the default content.
  let { header, children } = $props();
</script>

<div class="card">
  <div class="card-head">{@render header?.()}</div>
  {@render children?.()}
</div>

<style>
  .card { margin: 6px 0; padding: 6px 8px; border: 1px solid #d4d4d8; background: #ffffff; }
  .card-head { margin-bottom: 4px; }
</style>
