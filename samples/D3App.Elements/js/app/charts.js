// Two charts built with d3: a bar chart with axes, a data join and transitions, and a line chart with d3-zoom (wheel and drag). Both are
// plain d3 code, the kind a page would carry; the sample's C# side drives the same d3 through its generated proxy.
import * as d3 from "d3";

const WIDTH = 640;
const HEIGHT = 220;
const MARGIN = { top: 16, right: 16, bottom: 28, left: 44 };

/** The datasets the timer cycles through; the first comes from sales.csv. */
export const datasets = [
  null,
  [{ month: "Jan", value: 120 }, { month: "Feb", value: 90 }, { month: "Mar", value: 200 }, { month: "Apr", value: 150 }, { month: "May", value: 40 }],
  [{ month: "Feb", value: 60 }, { month: "Mar", value: 80 }, { month: "Apr", value: 400 }, { month: "May", value: 220 }, { month: "Jun", value: 110 }, { month: "Jul", value: 70 }],
];

const thousands = d3.format(",.0f");

/**
 * Makes the bar chart in `parent`. `update(data)` joins the data to the bars (enter, update and exit) and animates the change; `settled()`
 * resolves when the animations have finished. The pointer moving over the chart marks the bar under it and writes the tooltip.
 */
export function createBarChart(parent, initial) {
  const svg = d3.select(parent).append("svg")
    .attr("id", "bar-chart").attr("width", WIDTH).attr("height", HEIGHT).attr("viewBox", [0, 0, WIDTH, HEIGHT]);
  const x = d3.scaleBand().range([MARGIN.left, WIDTH - MARGIN.right]).padding(0.2);
  const y = d3.scaleLinear().range([HEIGHT - MARGIN.bottom, MARGIN.top]);
  const gx = svg.append("g").attr("class", "x-axis").attr("transform", `translate(0,${HEIGHT - MARGIN.bottom})`);
  const gy = svg.append("g").attr("class", "y-axis").attr("transform", `translate(${MARGIN.left},0)`);
  const plot = svg.append("g").attr("class", "bars");
  const tip = svg.append("text").attr("id", "tip").attr("x", WIDTH - MARGIN.right).attr("y", MARGIN.top).attr("text-anchor", "end").attr("font-size", 12).text("");
  const pending = [];
  let current = [];
  const hovered = [];

  function update(data, duration = 300) {
    current = data;
    x.domain(data.map((d) => d.month));
    y.domain([0, d3.max(data, (d) => d.value)]).nice();
    const t = svg.transition().duration(duration);
    const track = (transition) => { pending.push(transition.end().catch(() => {})); return transition; };
    plot.selectAll("rect.bar")
      .data(data, (d) => d.month)
      .join(
        (enter) => enter.append("rect").attr("class", "bar").attr("fill", "steelblue")
          .attr("x", (d) => x(d.month)).attr("width", x.bandwidth()).attr("y", y(0)).attr("height", 0),
        (up) => up,
        (exit) => track(exit.transition(t).attr("y", y(0)).attr("height", 0)).remove().selection(),
      )
      .call((sel) => track(sel.transition(t)
        .attr("x", (d) => x(d.month)).attr("width", x.bandwidth())
        .attr("y", (d) => y(d.value)).attr("height", (d) => y(0) - y(d.value))));
    track(gx.transition(t).call(d3.axisBottom(x).tickSizeOuter(0)));
    track(gy.transition(t).call(d3.axisLeft(y).ticks(5).tickFormat(thousands)));
  }

  svg.on("pointermove", (event) => {
    const [px] = d3.pointer(event);
    const i = Math.floor((px - MARGIN.left) / x.step());
    const d = i >= 0 && i < current.length ? current[i] : null;
    plot.selectAll("rect.bar").classed("hot", (b) => d !== null && b === d);
    tip.text(d === null ? "" : `${d.month}: ${thousands(d.value)}`);
    hovered.push(d === null ? "-" : d.month);
  });

  update(initial, 0);
  return {
    svg: svg.node(),
    update,
    settled: async () => { while (pending.length) { await pending.shift(); } },
    hovered: () => hovered.slice(),
  };
}

/**
 * Makes the zoomable line chart in `parent`: a time axis over one year, `d3-zoom` on the svg (wheel zooms about the pointer, dragging pans) and
 * a clip so the line stays inside the plot. `transform()` is the current zoom transform.
 */
export function createZoomChart(parent) {
  const parse = d3.utcParse("%Y-%m-%d");
  const start = parse("2024-01-01");
  const data = d3.range(0, 101).map((i) => [d3.utcDay.offset(start, Math.round(i * 3.65)), 50 + (40 * Math.sin(i / 8))]);
  const svg = d3.select(parent).append("svg")
    .attr("id", "zoom-chart").attr("width", WIDTH).attr("height", HEIGHT).attr("viewBox", [0, 0, WIDTH, HEIGHT]);
  const x0 = d3.scaleUtc().domain([start, parse("2024-12-31")]).range([MARGIN.left, WIDTH - MARGIN.right]);
  const y = d3.scaleLinear().domain([0, 100]).range([HEIGHT - MARGIN.bottom, MARGIN.top]);
  svg.append("defs").append("clipPath").attr("id", "plot-clip").append("rect")
    .attr("x", MARGIN.left).attr("y", MARGIN.top).attr("width", WIDTH - MARGIN.left - MARGIN.right).attr("height", HEIGHT - MARGIN.top - MARGIN.bottom);
  const gx = svg.append("g").attr("class", "x-axis").attr("transform", `translate(0,${HEIGHT - MARGIN.bottom})`);
  svg.append("g").attr("class", "y-axis").attr("transform", `translate(${MARGIN.left},0)`).call(d3.axisLeft(y).ticks(5));
  const path = svg.append("path").attr("class", "line").attr("clip-path", "url(#plot-clip)")
    .attr("fill", "none").attr("stroke", "#d95f02").attr("stroke-width", 1.5);
  const label = svg.append("text").attr("id", "zoom-label").attr("x", MARGIN.left + 4).attr("y", MARGIN.top + 12).attr("font-size", 12);
  const events = [];

  function draw(transform) {
    const x = transform.rescaleX(x0);
    gx.call(d3.axisBottom(x).ticks(6).tickSizeOuter(0));
    path.attr("d", d3.line().x((d) => x(d[0])).y((d) => y(d[1]))(data));
    const [a, b] = x.domain();
    label.text(`${d3.utcFormat("%b %d")(a)} to ${d3.utcFormat("%b %d")(b)} (${d3.format(".2f")(transform.k)}x)`);
  }

  const zoom = d3.zoom()
    .scaleExtent([1, 8])
    .extent([[MARGIN.left, 0], [WIDTH - MARGIN.right, HEIGHT]])
    .translateExtent([[MARGIN.left, -Infinity], [WIDTH - MARGIN.right, Infinity]])
    .on("start", (event) => events.push("start:" + (event.sourceEvent ? event.sourceEvent.type : "none")))
    .on("zoom", (event) => draw(event.transform))
    .on("end", () => events.push("end"));
  svg.call(zoom);
  draw(d3.zoomIdentity);
  return {
    svg: svg.node(),
    transform: () => d3.zoomTransform(svg.node()),
    events: () => events.slice(),
    reset: () => svg.call(zoom.transform, d3.zoomIdentity),
  };
}

/** Formats a date with a d3-time-format specifier; used by the page's header and by C#. */
export function stamp(text) {
  return d3.utcFormat("%A, %B %-d, %Y")(d3.utcParse("%Y-%m-%d")(text));
}
