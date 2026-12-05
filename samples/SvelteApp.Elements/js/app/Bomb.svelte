<script>
  // Throws while rendering once armed, so the surrounding <svelte:boundary> has something to catch.
  let { armed } = $props();
  const state = $derived.by(() => {
    if (armed) throw new Error('boom');
    return 'Calm';
  });
</script>

<span id="bomb">{state}</span>
