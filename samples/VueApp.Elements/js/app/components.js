// A component C# renders through the typed proxy of Vue: plain options with a string template, which the full build compiles.
export const Counter = {
  props: {
    label: { type: String, default: "Count" },
    start: { type: Number, default: 0 },
    step: { type: Number, default: 1 },
    // A shared count (a Vue `ref`) the component shows and writes to; C# changes it from outside.
    model: { type: Object, default: null },
  },
  emits: ["change"],
  data() { return { local: this.start }; },
  watch: { start(value) { this.local = value; } },
  computed: { value() { return this.model ? this.model.value : this.local; } },
  methods: {
    inc() {
      const next = this.value + this.step;
      if (this.model) { this.model.value = next; } else { this.local = next; }
      this.$emit("change", next);
    },
  },
  template: `<div class="vue-counter"><span id="counter-label">{{ label }}</span> <output id="counter-value">{{ value }}</output> <button id="counter-inc" type="button" @click="inc">+{{ step }}</button></div>`,
};
