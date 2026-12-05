<script>
  // The application: a header with a theme switch, three sections and an event log. It shares the theme with its children through context.
  import { setContext } from 'svelte';
  import Todos from './Todos.svelte';
  import Signup from './Signup.svelte';
  import Tools from './Tools.svelte';

  let { onEvent = () => {} } = $props();

  let theme = $state('light');
  let log = $state([]);

  // Children read the theme through a getter, so they see changes without being given new props.
  setContext('theme', { get current() { return theme; } });

  function note(message) {
    log = [...log.slice(-4), message];
    onEvent(message);
  }
</script>

<!-- A listener on the window, removed when the component is destroyed. -->
<svelte:window onkeydown={(e) => { if (e.key === 'Escape') note('window:Escape'); }} />

<div id="app" class="app {theme}">
  <header>
    <h1>Svelte sample</h1>
    <button type="button" id="theme-toggle" onclick={() => (theme = theme === 'light' ? 'dark' : 'light')}>Theme: {theme}</button>
  </header>
  <Todos {note} />
  <Signup {note} />
  <Tools {note} />
  <ol id="event-log">
    {#each log as message, i (i)}
      <li>{message}</li>
    {/each}
  </ol>
</div>

<style>
  h1 { margin: 0 0 6px; font-size: 20px; }
  header { display: flex; gap: 12px; align-items: center; }
  button { height: 24px; padding: 0 8px; border: 1px solid #d4d4d8; border-radius: 4px; background: #f4f4f5; font-size: 12px; }
  .app { padding: 4px; }
  .dark { background: #27272a; color: #fafafa; }
  ol { margin: 8px 0 0; padding-left: 20px; }
  /* the page rules: the host markup is styled by OneUI, so rules for elements Svelte creates live here */
  :global(#root h1) { margin: 0 0 6px; font-size: 20px; }
  :global(#root h2) { margin: 12px 0 6px; font-size: 15px; }
  :global(#root header) { display: flex; gap: 12px; align-items: center; }
  :global(#root ul) { margin: 0; padding: 0; list-style: none; }
  :global(#root li) { display: flex; gap: 6px; align-items: center; height: 24px; }
  :global(#root li.done .text) { color: #71717a; text-decoration: line-through; }
  :global(#root button) { height: 24px; padding: 0 8px; border: 1px solid #d4d4d8; border-radius: 4px; background: #f4f4f5; font-size: 12px; }
  :global(#root button[aria-pressed="true"]) { background: #e4e4e7; font-weight: 700; }
  :global(#root input[type="text"]), :global(#root select), :global(#root textarea) { box-sizing: border-box; width: 220px; border: 1px solid #d4d4d8; font-size: 13px; }
  :global(#root label) { display: block; margin-top: 6px; }
  :global(#root .error) { display: block; color: #b91c1c; font-size: 12px; }
  :global(#root #app.dark) { background: #27272a; color: #fafafa; }
</style>
