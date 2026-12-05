import { Chart, ChartType } from "chart.js";

/** The page's colours, one per series. */
export const palette: string[];

/** The chart the page mounted on the canvas with this id: `line` or `bar` (numbers over text labels), or `undefined`. */
export function seriesChart(id: string): Chart<ChartType, number[], string> | undefined;

/** Starts three data updates, 50 ms apart, that change a bar and a point of the line chart's second series. */
export function startTicker(): void;

/** Gives the chart's container a width in CSS pixels; the chart follows through its resize observer. */
export function setWidth(id: string, width: number): void;
