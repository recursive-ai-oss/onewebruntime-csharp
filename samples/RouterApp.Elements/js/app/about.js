// A lazy route module: the router imports it with import() the first time /about is visited.
import { createElement as h } from "react";
import { useLoaderData } from "react-router";

export const handle = { title: "About" };

export function loader() {
  return { loadedAt: "lazy" };
}

export function Component() {
  const data = useLoaderData();
  return h("div", { id: "about" }, h("h2", null, "About"), h("p", null, "This page came from a lazy module (" + data.loadedAt + ")."));
}
