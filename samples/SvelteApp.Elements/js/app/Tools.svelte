<script>
  // Tools: context, a transition, an {#await} block, an error boundary, an action with a ResizeObserver, pointer events and a child with snippet props.
  import { getContext } from 'svelte';
  import { fade, slide } from 'svelte/transition';
  import { size } from './actions.js';
  import Bomb from './Bomb.svelte';
  import Card from './Card.svelte';

  let { note } = $props();

  const theme = getContext('theme');
  let armed = $state(false);
  let panel = $state(false);
  let lookup = $state(null);
  let measured = $state('unmeasured');
  let wide = $state(false);
  let pointer = $state(0);

  function find() {
    lookup = fetch('/app/lookup.json').then((r) => r.json());
  }
</script>

<section id="tools" data-theme={theme.current}>
  <h2>Tools</h2>
  <button type="button" id="panel-toggle" onclick={() => (panel = !panel)}>{panel ? 'Hide panel' : 'Show panel'}</button>
  {#if panel}
    <div id="fade-panel" transition:fade={{ duration: 60 }}>
      <Card>
        {#snippet header()}<strong id="card-title">Panel</strong>{/snippet}
        <p id="card-body">Fades in and out ({theme.current})</p>
      </Card>
    </div>
  {/if}

  <button type="button" id="lookup-start" onclick={find}>Look up</button>
  {#if lookup}
    {#await lookup}
      <p id="lookup-pending">Looking up…</p>
    {:then found}
      <p id="lookup-result" transition:slide={{ duration: 0 }}>{found.name}</p>
    {:catch error}
      <p id="lookup-error">{error.message}</p>
    {/await}
  {/if}

  <button type="button" id="arm" onclick={() => (armed = true)}>Arm</button>
  <svelte:boundary onerror={(e) => note('caught:' + e.message)}>
    <Bomb {armed} />
    {#snippet failed(error, reset)}
      <div id="boundary-fallback" role="alert">Something broke: {error.message}<button type="button" id="boundary-reset" onclick={() => { armed = false; reset(); }}>Try again</button></div>
    {/snippet}
  </svelte:boundary>

  <div>
    <div id="measure-box" style:width="{wide ? 200 : 120}px" style:height="30px" style:background="#e4e4e7" use:size={(s) => (measured = s)}></div>
    <span id="measure-size">{measured}</span>
    <button type="button" id="measure-toggle" onclick={() => (wide = !wide)}>Resize</button>
  </div>
  <div id="pad" role="presentation" onpointerdown={() => pointer++}>pointer {pointer}</div>
</section>

<style>
  h2 { margin: 12px 0 6px; font-size: 15px; }
  button { height: 24px; padding: 0 8px; border: 1px solid #d4d4d8; border-radius: 4px; background: #f4f4f5; font-size: 12px; }
  #pad { margin-top: 6px; width: 120px; height: 24px; border: 1px dashed #a1a1aa; }
</style>
