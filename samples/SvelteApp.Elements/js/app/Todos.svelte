<script>
  // Todos: bind:value, a keyed {#each} that is filtered and reordered (with animate:), snippets, an action, fetch through the page's resolver.
  import { flip } from 'svelte/animate';
  import { tooltip } from './actions.js';

  let { note } = $props();

  let items = $state([]);
  let loaded = $state(false);
  let filter = $state('all');
  let text = $state('');
  let input;

  const shown = $derived(items.filter((t) => filter === 'all' || (filter === 'done') === t.done));
  const open = $derived(items.filter((t) => !t.done).length);

  $effect(() => {
    let live = true;
    fetch('/app/items.json')
      .then((r) => r.json())
      .then((list) => {
        if (live) {
          items = list;
          loaded = true;
        }
      });
    return () => { live = false; };
  });

  function add() {
    const value = text.trim();
    if (!value) return;
    items.push({ id: Math.max(0, ...items.map((t) => t.id)) + 1, text: value, done: false });
    text = '';
    input.focus();
  }

  function move(id, by) {
    const i = items.findIndex((t) => t.id === id);
    const j = i + by;
    if (i < 0 || j < 0 || j >= items.length) return;
    [items[i], items[j]] = [items[j], items[i]];
  }

  function remove(id) {
    items = items.filter((t) => t.id !== id);
  }
</script>

{#snippet row(item)}
  <label>
    <input type="checkbox" bind:checked={item.done} />
    <span class="text">{item.text}</span>
  </label>
{/snippet}

<section id="todos">
  <h2>Todos</h2>
  <div class="filters" role="group">
    {#each ['all', 'open', 'done'] as f (f)}
      <button type="button" id="filter-{f}" aria-pressed={filter === f} onclick={() => (filter = f)}>{f}</button>
    {/each}
  </div>
  <ul id="todo-list">
    {#if loaded}
      {#each shown as item (item.id)}
        <li data-id={item.id} class:done={item.done} animate:flip={{ duration: 0 }}>
          {@render row(item)}
          <button type="button" class="up" aria-label="Move up" onclick={() => move(item.id, -1)}>&uarr;</button>
          <button type="button" class="down" aria-label="Move down" onclick={() => move(item.id, 1)}>&darr;</button>
          <button type="button" class="remove" aria-label="Remove" use:tooltip={'Remove ' + item.text} onclick={() => remove(item.id)}>&times;</button>
        </li>
      {/each}
    {:else}
      <li class="loading">Loading…</li>
    {/if}
  </ul>
  <div class="add">
    <input
      id="todo-text"
      type="text"
      placeholder="New todo"
      bind:this={input}
      bind:value={text}
      onkeydown={(e) => { if (e.key === 'Enter') { note('keydown:Enter'); add(); } }}
      onfocus={() => note('focus:todo-text')}
      onblur={() => note('blur:todo-text')}
    />
    <button type="button" id="todo-add" onclick={add}>Add</button>
  </div>
  <p id="todo-count">{open} open of {items.length}</p>
</section>

<style>
  h2 { margin: 12px 0 6px; font-size: 15px; }
  ul { margin: 0; padding: 0; list-style: none; }
  li { display: flex; gap: 6px; align-items: center; height: 24px; }
  li.done .text { color: #71717a; text-decoration: line-through; }
  button { height: 24px; padding: 0 8px; border: 1px solid #d4d4d8; border-radius: 4px; background: #f4f4f5; font-size: 12px; }
  button[aria-pressed='true'] { background: #e4e4e7; font-weight: 700; }
  input[type='text'] { box-sizing: border-box; width: 220px; border: 1px solid #d4d4d8; font-size: 13px; }
</style>
