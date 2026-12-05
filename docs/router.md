# react-router in a OneApp window

`samples/RouterApp` runs a React 19 application with **react-router 8** (a data router over `history`) from npm in a OneApp window, and drives the same router from C# through a generated proxy. Same-document history and location are the platform's app tier; navigation to another document is not part of it.

## The pieces

- **`samples/RouterApp.Elements`**: `<JsPackage>` items for `react`, `react-dom` and `react-router` (declarations from `@types/react`, `@types/react-dom` and the package's own), the application's modules under `js/app/` and the proxies the generator writes. `js/app/router.js` is the application: nested routes with layouts, URL parameters, search parameters (`useSearchParams` and a `GET` form), loaders that `fetch` through the resolver, a `POST` form action that validates and redirects, `NavLink` active and pending states, `useNavigate`, a redirect route, a `*` route for 404, route and root error elements, a lazy route (`lazy: () => import(...)`) and `ScrollRestoration`. It exports `router`, the object `createBrowserRouter` made.
- **`js/owr/types/owr-router-app@1.0.0/index.d.ts`**: the surface C# needs from that router (`navigate`, `state`, `subscribe`) as a small interface. react-router's own declarations export one name for a component and for the data router's type, which the proxy generator cannot split yet, so the application module declares what it hands to C#; the router object satisfies it as it is.
- **`samples/RouterApp`**: the window. The shell has one element, `#root`, and a status line; the base URL is the app origin the window claims.

## From C#

```csharp
AppRouter router = RouterAppHost.Router;                       // the page's router, typed
await router.Navigate("/users/2");                            // runs loaders and actions like a link click
string path = router.State.Location.Pathname;                  // "/users/2"
string id = router.State.Matches[^1].Params["id"]!;            // "2"
await router.Navigate(-1);                                     // like the back button
router.Subscribe(state => ...);                                // every state change; RouterAppHost.RouterChanged wraps it as an event
```

Nothing here uses `JsValue`. Arrays of proxy classes (`RouteMatch[]`) and `Record<string, T>` (`Params`) convert through the list and dictionary conversions the generator registers (`JsConversions.List`, `JsConversions.Dictionary`).

## Running and checking

- `RouterApp --headless --tour [--capture <dir>]` prints one `label: facts` line per step: the location, `history.length`, the shape of `history.state` (keys, `idx`, key type; the router's key itself is random), the title, active links, what the route shows, the form and search state and `scrollY`.
- `tests/OneWebRuntime.Samples.Tests/RouterAppTests.cs` asserts the tour and drives the router from C#.
- `testdata/oracle/router/run-compare.sh <work dir>` runs the same 45 steps (`trace.json`) on Chrome for Testing and on the window and compares the facts step by step, and the pixels at four steps.

## What the router needed from the platform

Found by running it, each with a test:

- A listener the window's own input calls into script runs in the document's settings object, so `new Request("/relative")` and `fetch` inside it resolve against the document (a router's loader runs from a click listener).
- Proxies convert a script array of generated classes to `IReadOnlyList<T>` and a record to `IReadOnlyDictionary<string, T>`.
- Proxy generator: a method type parameter named like a generated type is renamed (`Arg` suffix); resolved name collisions are information (`OWR005`), not warnings.

react-router 8 does not use the Navigation API; it uses `history.pushState` / `replaceState`, `popstate`, `sessionStorage` (scroll positions) and `window.scrollTo`.

## Known differences

The 45-step Chrome for Testing trace (156.0.8078.47) compares the facts after every step: **0 divergences**. Settled by the trace:

- **Start URL.** The Chrome fixture is a file served at `/index.html`; the window's page is `/`. The fixture page calls `history.replaceState(null, "", "/")` before the router is created, so both start at the same URL (without it the router, correctly, matches no route at `/index.html`).
- **`history.length`.** Chrome's driver tab starts with an entry before the page's own, so its `history.length` is one higher throughout. The facts report the length relative to the page's first entry (observed: a constant +1 from the first step on, with every later change identical); a missing or extra entry in either engine would still show.
- **Scroll bars.** The Chrome trace runs with scroll bars hidden. The window draws classic scroll bars when a page scrolls (observed in a capture of the long page: a thumb and arrows at the right edge), which is what a user of the window sees, but not what the oracle shows. The sample's style sheet sets `html { scrollbar-width: none }` so the two captures compare; the window honours it. Layout and scroll positions are unaffected (the facts, including `scrollY` 600 after going back to the long page, match).
- **Pixels.** At the four snapshot steps (mounted, saved the user, searched, back to the long page) the two captures differ in 3,400 to 4,300 of 1,080,000 pixels; the diff images are in the run's output.

The PNG reader of the comparison tool decodes every colour type, bit depth and interlace method (a capture written as a 4-bit palette image failed to compare before).
