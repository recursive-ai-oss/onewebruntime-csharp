// The page: loads sales.csv through the resolver, builds both charts, and updates the bars from a timer (twice, then it stops).
import * as d3 from "d3";
import { createBarChart, createZoomChart, datasets, stamp } from "./charts.js";

const rows = await d3.csv("/app/sales.csv", d3.autoType);
datasets[0] = rows.map((r) => ({ month: r.month, value: r.value }));

d3.select("#stamp").text(stamp("2024-03-15"));
const bars = createBarChart(document.getElementById("bars"), datasets[0]);
const zoom = createZoomChart(document.getElementById("zoom"));
window.__bars = bars;
window.__zoom = zoom;
window.__datasets = datasets;
window.__ticks = 0;

// Live data: a timer replaces the data twice, then stops itself.
const timer = d3.interval(() => {
  window.__ticks += 1;
  bars.update(datasets[window.__ticks]);
  if (window.__ticks === 2) { timer.stop(); }
}, 1500);
window.__timer = timer;
window.__d3Ready = true;
