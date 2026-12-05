// The application's routes: a data router (loaders and actions) over the browser's history. The module exports the router so the page's
// other scripts and C# can navigate it and read its state.
import { createElement as h, Fragment, useEffect } from "react";
import {
  createBrowserRouter, Form, isRouteErrorResponse, Link, NavLink, Outlet, redirect, ScrollRestoration, useActionData, useLoaderData,
  useLocation, useMatches, useNavigate, useNavigation, useParams, useRouteError, useSearchParams,
} from "react-router";

// The data the loaders read: fetched once through the resolver, then kept (new users from the form are added to it).
let usersPromise;
function users() {
  usersPromise ??= fetch("/app/users.json").then(r => r.json());
  return usersPromise;
}

function Root() {
  const navigation = useNavigation();
  const matches = useMatches();
  const title = [...matches].reverse().map(m => m.handle && m.handle.title).find(Boolean) || "App";
  useEffect(() => { document.title = title; }, [title]);
  const link = (to, text, end) => h(NavLink, { key: to, to, end, className: ({ isActive, isPending }) => (isActive ? "active" : isPending ? "pending" : "") }, text);
  return h(Fragment, null,
    h("nav", { id: "nav" }, link("/", "Home", true), link("/users", "Users"), link("/search", "Search"), link("/about", "About"), link("/long", "Long"), link("/old", "Old")),
    h("p", { id: "nav-state" }, navigation.state),
    h("main", { id: "view" }, h(Outlet)),
    h(ScrollRestoration));
}

function RootError() {
  const error = useRouteError();
  return h("div", { id: "error" }, h("h2", null, "Something went wrong"),
    h("p", { className: "message" }, isRouteErrorResponse(error) ? error.status + " " + error.statusText : String(error && error.message || error)),
    h(Link, { to: "/" }, "Back home"));
}

function Home() {
  return h("div", { id: "home" }, h("h2", null, "Home"), h("p", null, "Nested routes, loaders, actions and redirects."));
}

function UsersLayout() {
  const list = useLoaderData();
  const navigate = useNavigate();
  return h("div", { id: "users" }, h("h2", null, "Users"),
    h("ul", { id: "user-list" }, list.map(u => h("li", { key: u.id }, h(NavLink, { to: String(u.id), className: ({ isActive }) => (isActive ? "active" : "") }, u.name)))),
    h("p", null, h(Link, { to: "new", id: "add-user" }, "Add user"), " ", h("button", { type: "button", id: "go-grace", onClick: () => navigate("/users/2") }, "Open Grace")),
    h("div", { id: "user-pane" }, h(Outlet)));
}

function UsersIndex() {
  return h("p", { id: "pick" }, "Pick a user.");
}

async function userLoader({ params }) {
  const user = (await users()).find(u => String(u.id) === params.id);
  if (!user) throw new Response("No such user", { status: 404, statusText: "Not Found" });
  return user;
}

function UserDetail() {
  const user = useLoaderData();
  const params = useParams();
  return h("div", { id: "user" }, h("h3", null, user.name), h("p", null, user.role), h("p", { className: "param" }, "id=" + params.id));
}

function UserError() {
  const error = useRouteError();
  return h("p", { id: "user-error" }, isRouteErrorResponse(error) ? "User " + error.status + ": " + error.data : String(error));
}

async function newUserAction({ request }) {
  const form = await request.formData();
  const name = String(form.get("name") || "").trim();
  if (!name) return { error: "Name is required" };
  const list = await users();
  const user = { id: Math.max(0, ...list.map(u => u.id)) + 1, name, role: String(form.get("role")) };
  list.push(user);
  return redirect("/users/" + user.id);
}

function NewUser() {
  const result = useActionData();
  const navigation = useNavigation();
  return h(Form, { method: "post", id: "new-user" },
    h("label", null, "Name ", h("input", { type: "text", name: "name", id: "u-name" })),
    h("label", null, "Role ", h("select", { name: "role", id: "u-role", defaultValue: "reader" }, ["reader", "writer", "admin"].map(r => h("option", { key: r, value: r }, r)))),
    result && result.error ? h("span", { className: "error", id: "u-error" }, result.error) : null,
    h("button", { type: "submit", id: "u-save" }, navigation.state === "submitting" ? "Saving" : "Save"));
}

async function searchLoader({ request }) {
  const url = new URL(request.url);
  const q = (url.searchParams.get("q") || "").toLowerCase();
  const sort = url.searchParams.get("sort") || "asc";
  const found = (await users()).filter(u => u.name.toLowerCase().includes(q)).map(u => u.name);
  found.sort();
  if (sort === "desc") found.reverse();
  return { q, sort, found };
}

function Search() {
  const { q, sort, found } = useLoaderData();
  const [params, setParams] = useSearchParams();
  return h("div", { id: "search" }, h("h2", null, "Search"),
    h(Form, { method: "get", id: "search-form" }, h("input", { type: "text", name: "q", id: "q", defaultValue: q }), h("button", { type: "submit", id: "search-go" }, "Go")),
    h("p", null, h("button", { type: "button", id: "sort-asc", onClick: () => setParams(p => { p.set("sort", "asc"); return p; }) }, "A to Z"), " ",
      h("button", { type: "button", id: "sort-desc", onClick: () => setParams(p => { p.set("sort", "desc"); return p; }) }, "Z to A")),
    h("p", { id: "search-state" }, "q=" + q + " sort=" + sort + " params=" + params.toString()),
    h("ul", { id: "found" }, found.map(n => h("li", { key: n }, n))));
}

function Long() {
  // Rows with a visible number and border, so a scrolled page looks different from the top of it.
  const rows = Array.from({ length: 30 }, (_, i) => h("div", { key: i, className: "row" }, "Row " + (i + 1)));
  return h("div", { id: "long" }, h("h2", null, "Long page"), h("div", { id: "tall" }, rows));
}

function NotFound() {
  const location = useLocation();
  return h("div", { id: "not-found" }, h("h2", null, "Not found"), h("p", null, location.pathname));
}

export const router = createBrowserRouter([
  {
    path: "/", Component: Root, ErrorBoundary: RootError, handle: { title: "App" },
    children: [
      { index: true, Component: Home, handle: { title: "Home" } },
      {
        path: "users", Component: UsersLayout, loader: () => users().then(list => list.slice()), handle: { title: "Users" },
        children: [
          { index: true, Component: UsersIndex },
          { path: "new", Component: NewUser, action: newUserAction, handle: { title: "New user" } },
          { path: ":id", Component: UserDetail, loader: userLoader, ErrorBoundary: UserError, handle: { title: "User" } },
        ],
      },
      { path: "search", Component: Search, loader: searchLoader, handle: { title: "Search" } },
      { path: "old", loader: () => redirect("/users") },
      { path: "about", lazy: () => import("./about.js") },
      { path: "long", Component: Long, handle: { title: "Long" } },
      { path: "boom", loader: () => { throw new Error("boom"); } },
      { path: "*", Component: NotFound, handle: { title: "Not found" } },
    ],
  },
]);
