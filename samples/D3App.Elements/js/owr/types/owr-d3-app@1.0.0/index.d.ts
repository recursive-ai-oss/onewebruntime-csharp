/** One bar: a month and its value. */
export interface Datum {
  month: string;
  value: number;
}

/** A zoom transform: scale and translation. */
export interface Transform {
  k: number;
  x: number;
  y: number;
}

/** The bar chart the page builds with d3. */
export interface BarChart {
  /** Joins the data to the bars and animates the change over `duration` milliseconds (300 by default). */
  update(data: Datum[], duration?: number): void;
  /** Resolves when the animations have finished. */
  settled(): Promise<void>;
  /** The month under the pointer at each pointer move so far, "-" for none. */
  hovered(): string[];
}

/** The zoomable line chart the page builds with d3. */
export interface ZoomChart {
  /** The current zoom transform. */
  transform(): Transform;
  /** The zoom events seen so far. */
  events(): string[];
  /** Zooms back to the identity. */
  reset(): void;
}

/** Makes the bar chart in `parent`. */
export function createBarChart(parent: Element, initial: Datum[]): BarChart;

/** Makes the zoomable line chart in `parent`. */
export function createZoomChart(parent: Element): ZoomChart;

/** The datasets the page's timer cycles through; the first is the CSV's rows. */
export const datasets: Datum[][];

/** Formats an ISO date as the page's header does. */
export function stamp(text: string): string;
