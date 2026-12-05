// The page's entry module: mounts the editors and exposes what script and C# reach.
import { mountAll, idle, lastActivityTime } from "./editor.js";

mountAll();
window.__idle = idle;
window.__ready = true;
// When the editors were made, and when one last updated: a timing run reads the page's own clock.
window.__readyAt = performance.now();
window.__lastActivity = lastActivityTime;
