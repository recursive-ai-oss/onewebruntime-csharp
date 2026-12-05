<script>
  // A form with bind:value on a text input, a select and a textarea, bind:checked, bind:group, validation and submit/reset handlers.
  let { note } = $props();

  const blank = () => ({ name: '', role: 'reader', agree: false, bio: '', level: 'new' });
  let values = $state(blank());
  let touched = $state({});
  let submitted = $state(null);

  const errors = $derived({
    ...(values.name.trim().length < 2 && { name: 'Name needs two characters' }),
    ...(!values.agree && { agree: 'Please agree' }),
    ...(values.bio.length > 40 && { bio: 'Bio is too long' }),
  });

  function submit(e) {
    e.preventDefault();
    touched = { name: true, agree: true, bio: true };
    if (Object.keys(errors).length === 0) {
      submitted = { ...values };
      note('submit:ok');
    } else {
      note('submit:invalid');
    }
  }

  function reset() {
    values = blank();
    touched = {};
    submitted = null;
  }
</script>

<form id="signup" novalidate onsubmit={submit} onreset={reset}>
  <h2>Sign up</h2>
  <label for="f-name">Name</label>
  <input id="f-name" type="text" bind:value={values.name} onblur={() => (touched.name = true)} />
  {#if touched.name && errors.name}<span class="error">{errors.name}</span>{/if}
  <label for="f-role">Role</label>
  <select id="f-role" bind:value={values.role} onblur={() => (touched.role = true)}>
    <option value="reader">Reader</option>
    <option value="writer">Writer</option>
    <option value="editor">Editor</option>
  </select>
  <label class="check"><input id="f-agree" type="checkbox" bind:checked={values.agree} onblur={() => (touched.agree = true)} /> I agree</label>
  {#if touched.agree && errors.agree}<span class="error">{errors.agree}</span>{/if}
  <fieldset>
    <legend>Level</legend>
    {#each ['new', 'regular'] as level (level)}
      <label class="check"><input type="radio" name="level" id="f-level-{level}" value={level} bind:group={values.level} /> {level}</label>
    {/each}
  </fieldset>
  <label for="f-bio">Bio</label>
  <textarea id="f-bio" rows="3" bind:value={values.bio} onblur={() => (touched.bio = true)}></textarea>
  {#if touched.bio && errors.bio}<span class="error">{errors.bio}</span>{/if}
  <div class="buttons"><button type="submit" id="signup-submit">Submit</button><button type="reset" id="signup-reset">Reset</button></div>
  {#if submitted}<p id="signup-result">Welcome {submitted.name} ({submitted.role}, {submitted.level})</p>{/if}
</form>

<style>
  h2 { margin: 12px 0 6px; font-size: 15px; }
  label { display: block; margin-top: 6px; }
  .error { display: block; color: #b91c1c; font-size: 12px; }
  button { height: 24px; padding: 0 8px; border: 1px solid #d4d4d8; border-radius: 4px; background: #f4f4f5; font-size: 12px; }
  input[type='text'], select, textarea { box-sizing: border-box; width: 220px; border: 1px solid #d4d4d8; font-size: 13px; }
  fieldset { margin: 6px 0 0; padding: 0; border: 0; }
  legend { padding: 0; }
</style>
