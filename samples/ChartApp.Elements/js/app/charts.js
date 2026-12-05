// The four charts of the page, one plugin of the page's own and the page's timers. Chart.js comes from npm (resolved by the build); nothing here is specific to a host.
import { Chart, registerables } from "chart.js";

Chart.register(...registerables);
Chart.defaults.font.family = "sans-serif";
Chart.defaults.animation.duration = 200;

export const palette = ["#2563eb", "#dc2626", "#16a34a", "#d97706", "#9333ea", "#0891b2"];

// The time of the last thing a chart did or was asked to do: a page is "idle" when the animations and the throttled hover handling have finished.
let lastActivity = performance.now();
export const touch = () => { lastActivity = performance.now(); };
export const idle = () => performance.now() - lastActivity > 250;

// A plugin of the page's own: it counts updates per chart and paints a small marker in the corner of the chart area after the datasets.
export const updates = {};
export const badge = {
  id: "badge",
  afterUpdate(chart) { updates[chart.canvas.id] = (updates[chart.canvas.id] ?? 0) + 1; },
  afterDatasetsDraw(chart, _args, options) {
    const { ctx, chartArea } = chart;
    ctx.save();
    ctx.fillStyle = options.color ?? "#ff00ff";
    ctx.fillRect(chartArea.right - 10, chartArea.top, 10, 10);
    ctx.restore();
  },
};
// Registered everywhere, so every render counts as activity; the badge itself only draws where a chart asks for it.
Chart.register({ id: "activity", afterRender: touch, afterEvent: touch, afterUpdate: touch });

export const charts = {};
export const events = [];

function mount(id, config) {
  const canvas = document.createElement("canvas");
  canvas.id = id;
  document.getElementById(id + "-box").appendChild(canvas);
  canvas.addEventListener("mousemove", touch);
  canvas.addEventListener("click", touch);
  const chart = new Chart(canvas, config);
  charts[id] = chart;
  return chart;
}

export function mountAll() {
  const common = { responsive: true, maintainAspectRatio: false };
  mount("line", {
    type: "line",
    data: {
      labels: ["Jan", "Feb", "Mar", "Apr", "May", "Jun"],
      datasets: [
        { label: "Sales", data: [12, 19, 3, 5, 2, 3], borderColor: palette[0], backgroundColor: palette[0], pointRadius: 4 },
        { label: "Costs", data: [7, 11, 5, 8, 3, 7], borderColor: palette[1], backgroundColor: palette[1], pointRadius: 4 },
      ],
    },
    options: {
      ...common,
      interaction: { mode: "index", intersect: false },
      plugins: { legend: { align: "start" }, badge: { color: "#ff00ff" } },
      onClick: (_e, active) => events.push("line click " + active.length),
    },
    plugins: [badge],
  });
  mount("bar", {
    type: "bar",
    data: {
      labels: ["Red", "Blue", "Yellow", "Green"],
      datasets: [{ label: "Votes", data: [12, 19, 3, 5], backgroundColor: [palette[1], palette[0], palette[3], palette[2]] }],
    },
    options: { ...common, scales: { y: { beginAtZero: true } }, plugins: { legend: { align: "start" } } },
  });
  mount("doughnut", {
    type: "doughnut",
    data: {
      labels: ["North", "South", "East", "West"],
      datasets: [{ label: "Share", data: [30, 20, 25, 25], backgroundColor: [palette[0], palette[2], palette[3], palette[4]], borderWidth: 0 }],
    },
    options: { ...common, plugins: { legend: { position: "bottom", align: "start" } } },
  });
  mount("scatter", {
    type: "scatter",
    data: {
      datasets: [{ label: "Samples", data: [{ x: -10, y: 0 }, { x: 0, y: 10 }, { x: 10, y: 5 }, { x: 15, y: 20 }], backgroundColor: palette[5], pointRadius: 5 }],
    },
    options: { ...common, plugins: { legend: { align: "start" } } },
  });
}

// Data that changes on a timer: three ticks, 50 ms apart, each adds to a bar and to a point of the line's second series.
export let ticks = 0;
export function startTicker() {
  const handle = setInterval(() => {
    ticks++;
    charts.bar.data.datasets[0].data[1] += 5;
    charts.line.data.datasets[1].data[ticks] += 2;
    charts.bar.update();
    charts.line.update();
    if (ticks === 3) clearInterval(handle);
  }, 50);
}

// The container of a chart changes size: the chart follows through its ResizeObserver.
export function setWidth(id, width) {
  document.getElementById(id + "-box").style.width = width + "px";
  touch();
}

export const seriesChart = (id) => charts[id];
