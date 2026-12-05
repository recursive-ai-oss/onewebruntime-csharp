// The page's entry module: mounts the charts and exposes what script and C# reach.
import { mountAll, charts, events, ticks, startTicker, setWidth, idle, updates } from "./charts.js";

mountAll();
window.__charts = charts;
window.__events = events;
window.__ticks = () => ticks;
window.__idle = idle;
window.__updates = updates;
window.__startTicker = startTicker;
window.__setWidth = setWidth;
window.__chartsReady = true;
