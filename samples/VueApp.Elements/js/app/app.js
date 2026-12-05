// A small Vue application: the runtime template compiler of Vue's full browser build turns the string templates into render functions in the
// page, so the page runs `new Function` and every directive the compiler knows. `Vue` is the module namespace of the build the page chose.
export function mountApp(Vue, events) {
  const {
    createApp, ref, reactive, computed, watch, watchEffect, nextTick, h, provide, inject,
    onMounted, onUpdated, onActivated, onDeactivated, onBeforeUnmount, onUnmounted,
  } = Vue;
  const log = (text) => events.push(text);
  let uid = 0;

  // A custom directive: tints its element, numbers it when it is created so a trace can tell a moved row from a rebuilt one.
  const tint = {
    mounted(el, binding) { el.dataset.uid = String(++uid); el.dataset.tint = binding.value || ""; },
    updated(el, binding) { el.dataset.tint = binding.value || ""; },
  };

  // Two tabs under <KeepAlive>: their counters survive switching.
  const makeTab = (name) => ({
    name,
    data() { return { n: 0 }; },
    setup() {
      onMounted(() => log(name + " mounted"));
      onActivated(() => log(name + " activated"));
      onDeactivated(() => log(name + " deactivated"));
      onUnmounted(() => log(name + " unmounted"));
    },
    template: `<div class="tab" :id="'tab-' + $options.name"><span class="tab-name">{{ $options.name }}</span> <button type="button" class="tab-inc" @click="n++">{{ n }}</button></div>`,
  });
  const TabA = makeTab("A");
  const TabB = makeTab("B");

  // The error boundary: a child that throws while rendering is caught here and replaced by a message.
  const Bomb = {
    props: { armed: Boolean },
    render() {
      if (this.armed) throw new Error("boom");
      return h("span", { id: "bomb" }, "calm");
    },
  };
  const Boundary = {
    data() { return { error: null }; },
    errorCaptured(err, instance, info) {
      this.error = err.message;
      log("errorCaptured: " + err.message + " [" + info + "]");
      return false;
    },
    methods: { clear() { this.error = null; } },
    template: `<div id="boundary"><p v-if="error" id="boundary-error">Caught: {{ error }}</p><slot v-else /></div>`,
  };

  // Reads a theme another component provided.
  const Badge = {
    setup() {
      const theme = inject("theme", ref("none"));
      return { theme };
    },
    template: `<span id="badge" :data-theme="theme">badge:{{ theme }}</span>`,
  };

  // An async setup under <Suspense>: it fetches a file the page serves and the boundary shows the fallback meanwhile.
  const Remote = {
    async setup() {
      // A page (or a trace) can hold the component back with a promise of its own: the pending state is then observable without a race against the fetch.
      await window.__remoteGate;
      const response = await fetch("/app/items.json");
      const data = await response.json();
      return { title: data.title, count: data.items.length };
    },
    template: `<p id="remote">{{ title }}: {{ count }} items</p>`,
  };

  // A component with a required prop: rendering it without the prop makes the development build warn.
  const Strict = {
    props: { label: { type: String, required: true } },
    template: `<i id="strict">{{ label }}</i>`,
  };

  // A component with its own v-model and an emit, for props down and events up.
  const Stepper = {
    props: { modelValue: { type: Number, default: 0 } },
    emits: ["update:modelValue", "bump"],
    methods: {
      up() { this.$emit("update:modelValue", this.modelValue + 1); this.$emit("bump", this.modelValue + 1); },
    },
    template: `<span class="stepper"><button type="button" id="stepper-up" @click="up">+</button><output id="stepper-value">{{ modelValue }}</output></span>`,
  };

  const Root = {
    components: { TabA, TabB, Bomb, Boundary, Badge, Remote, Strict, Stepper },
    setup() {
      // v-model targets
      const form = reactive({ name: "", agree: false, color: "green", tags: ["b"], notes: "", size: "m", age: 0 });
      const submitted = ref("");
      const summary = computed(() => [form.name || "(no name)", form.agree ? "agreed" : "not agreed", form.color, form.tags.join("+") || "-", form.size].join(" | "));

      // the keyed list
      const items = ref([
        { id: 1, label: "Alpha", done: false },
        { id: 2, label: "Bravo", done: true },
        { id: 3, label: "Charlie", done: false },
        { id: 4, label: "Delta", done: false },
      ]);
      const filter = ref("");
      const visible = computed(() => items.value.filter((i) => i.label.toLowerCase().includes(filter.value.toLowerCase())));
      const total = computed(() => visible.value.length + "/" + items.value.length);
      const newLabel = ref("");
      const add = () => {
        const label = newLabel.value.trim();
        if (label) { items.value.push({ id: Math.max(0, ...items.value.map((i) => i.id)) + 1, label, done: false }); newLabel.value = ""; }
      };
      const reverse = () => { items.value = items.value.slice().reverse(); };
      const rotate = () => { items.value = [...items.value.slice(1), items.value[0]]; };
      const toggle = (item) => { item.done = !item.done; };

      // v-if, v-else, v-show, Teleport, Transition, KeepAlive, Suspense, provide/inject
      const shown = ref(true);
      const portalOn = ref(false);
      const fade = ref(false);
      const tab = ref("TabA");
      const suspenseOn = ref(false);
      const theme = ref("light");
      provide("theme", theme);
      const armed = ref(false);
      const boundary = ref(null);
      const strictOn = ref(false);

      // events with modifiers
      const clicks = reactive({ outer: 0, inner: 0, once: 0, prevented: 0, keys: [] });
      const href = ref("#unchanged");

      // ordering of watchers, hooks and promise jobs
      const tick = ref(0);
      // A plain array: a reactive one that the render reads would make every "updated" record cause another update.
      let order = [];
      const p = (s) => order.push(s);
      watch(tick, () => p("watch pre"));
      watch(tick, () => p("watch post"), { flush: "post" });
      watch(tick, () => p("watch sync"), { flush: "sync" });
      onUpdated(() => { if (order.length) p("updated"); });
      const runOrder = () => {
        order = [];
        p("sync 1");
        tick.value++;
        nextTick(() => p("nextTick"));
        Promise.resolve().then(() => p("promise"));
        queueMicrotask(() => p("microtask"));
        p("sync 2");
        // Written after the jobs above have run, outside the template so Vue does not render it.
        setTimeout(() => { document.getElementById("order-log").textContent = order.join(" > "); }, 0);
      };

      const effectLog = ref("");
      watchEffect(() => { effectLog.value = "effect:" + form.name.length + ":" + form.tags.length; });

      // state a fetch fills in
      const remote = ref({ title: "…", items: [] });
      onMounted(async () => {
        const response = await fetch("/app/items.json");
        remote.value = await response.json();
        log("fetched " + remote.value.items.length);
      });
      onBeforeUnmount(() => log("root unmounting"));

      const submit = () => { submitted.value = "submitted " + form.name; };
      const key = (name) => clicks.keys.push(name);
      const stepper = ref(2);
      const bumps = ref([]);

      return {
        form, submitted, summary, items, filter, visible, total, newLabel, add, reverse, rotate, toggle,
        shown, portalOn, fade, tab, suspenseOn, theme, armed, strictOn, clicks, href, tick, runOrder,
        effectLog, remote, submit, key, stepper, bumps, boundary,
        flip() { theme.value = theme.value === "light" ? "dark" : "light"; },
        clearBoundary() { armed.value = false; boundary.value.clear(); },
        outerClick() { clicks.outer++; },
        innerClick() { clicks.inner++; },
        onceClick() { clicks.once++; },
        preventedClick() { clicks.prevented++; },
      };
    },
    template: `
<div id="app-body">
  <h1>Vue {{ version }}</h1>

  <section id="form-section">
    <h2>Form</h2>
    <form id="form" @submit.prevent="submit">
      <input id="name" type="text" v-model.trim="form.name" placeholder="Name" v-tint="form.agree ? 'ok' : 'wait'" @keydown.esc="form.name = ''" @keyup.enter="key('enter')">
      <label><input id="agree" type="checkbox" v-model="form.agree"> Agree</label>
      <select id="color" v-model="form.color"><option value="red">Red</option><option value="green">Green</option><option value="blue">Blue</option></select>
      <select id="tags" multiple v-model="form.tags"><option value="a">A</option><option value="b">B</option><option value="c">C</option></select>
      <label><input id="size-s" type="radio" value="s" v-model="form.size"> S</label>
      <label><input id="size-m" type="radio" value="m" v-model="form.size"> M</label>
      <textarea id="notes" v-model="form.notes"></textarea>
      <input id="age" type="text" v-model.number.lazy="form.age">
      <button id="send" type="submit">Send</button>
    </form>
    <p id="summary">{{ summary }}</p>
    <p id="submitted">{{ submitted }}</p>
    <p id="effect">{{ effectLog }}</p>
    <p id="notes-length">{{ form.notes.length }} {{ typeof form.age }}</p>
  </section>

  <section id="list-section">
    <h2>List <small id="total">{{ total }}</small></h2>
    <input id="filter" type="text" v-model="filter" placeholder="Filter">
    <input id="new-label" type="text" v-model="newLabel" @keyup.enter="add" placeholder="New item">
    <button id="reverse" type="button" @click="reverse">Reverse</button>
    <button id="rotate" type="button" @click="rotate">Rotate</button>
    <ul id="items">
      <li v-for="(item, index) in visible" :key="item.id" :class="{ done: item.done }" :data-id="item.id" v-tint="item.done ? 'done' : 'open'" @click="toggle(item)">{{ index + 1 }}. {{ item.label }}</li>
      <li v-if="visible.length === 0" class="empty">Nothing matches</li>
    </ul>
    <p id="fetched">{{ remote.title }}: {{ remote.items.join(', ') }}</p>
  </section>

  <section id="toggles">
    <h2>Toggles</h2>
    <button id="toggle-shown" type="button" @click="shown = !shown">Toggle shown</button>
    <p id="v-show" v-show="shown">visible by v-show</p>
    <p v-if="shown" id="v-if">v-if on</p>
    <p v-else id="v-else">v-else</p>
    <button id="toggle-portal" type="button" @click="portalOn = !portalOn">Toggle portal</button>
    <Teleport to="#portal"><p v-if="portalOn" id="in-portal">teleported</p></Teleport>
    <button id="toggle-fade" type="button" @click="fade = !fade">Toggle fade</button>
    <Transition name="fade"><p v-if="fade" id="fader">fading</p></Transition>
    <button id="tab-a" type="button" @click="tab = 'TabA'">Tab A</button>
    <button id="tab-b" type="button" @click="tab = 'TabB'">Tab B</button>
    <KeepAlive><component :is="tab" /></KeepAlive>
    <button id="toggle-suspense" type="button" @click="suspenseOn = !suspenseOn">Toggle suspense</button>
    <Suspense v-if="suspenseOn"><Remote /><template #fallback><p id="fallback">Loading…</p></template></Suspense>
  </section>

  <section id="context">
    <h2>Context</h2>
    <button id="flip" type="button" @click="flip">Flip theme</button>
    <Badge />
    <Stepper v-model="stepper" @bump="bumps.push($event)" />
    <span id="stepper-log">{{ stepper }} [{{ bumps.join(',') }}]</span>
    <button id="arm" type="button" @click="armed = true">Arm</button>
    <button id="disarm" type="button" @click="clearBoundary">Disarm</button>
    <Boundary ref="boundary"><Bomb :armed="armed" /></Boundary>
    <button id="toggle-strict" type="button" @click="strictOn = !strictOn">Toggle strict</button>
    <Strict v-if="strictOn" />
  </section>

  <section id="events">
    <h2>Events</h2>
    <div id="outer" @click="outerClick"><button id="inner" type="button" @click.stop="innerClick">inner</button><button id="outer-only" type="button">outer only</button></div>
    <button id="once" type="button" @click.once="onceClick">once</button>
    <a id="link" :href="href" @click.prevent="preventedClick">link</a>
    <button id="order" type="button" @click="runOrder">Order</button>
    <p id="clicks">outer {{ clicks.outer }} inner {{ clicks.inner }} once {{ clicks.once }} prevented {{ clicks.prevented }} keys {{ clicks.keys.join(',') }}</p>
    <p id="order-log"></p><span id="tick">{{ tick }}</span>
  </section>
</div>`,
    computed: { version() { return Vue.version; } },
  };

  const app = createApp(Root);
  app.directive("tint", tint);
  const root = app.mount("#app");
  return { app, root };
}
