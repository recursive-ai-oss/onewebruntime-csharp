# Cookies

`CookieJar` is the cookie store: RFC 6265bis parsing, storage and retrieval, partitioned (CHIPS) cookies and the Public Suffix List. It is thread-safe, so pages on their own threads can share one.

## In a page

`WebHost.Cookies` is the jar of a host (a new in-memory one by default). `document.cookie` reads and writes it, and requests of the page carry its cookies and store what responses set. `CookieJar.Enabled = false` turns cookies off.

## Without a document

```csharp
var jar = new CookieJar();
var url = new Uri("https://example.com/account");
var request = new ResourceRequest(url, ResourceKind.Fetch);

// Around each hop of an HTTP exchange:
ResourceRequest outgoing = jar.AttachCookies(request, DateTimeOffset.UtcNow);
using ResourceResponse response = await send(outgoing);
jar.StoreCookies(outgoing, response, DateTimeOffset.UtcNow);

// Or by URL, with any HTTP client:
string header = jar.GetCookieHeader(url, new CookieContext(), DateTimeOffset.UtcNow);
jar.SetFromHeader("id=1; Path=/; HttpOnly", url, new CookieContext(), DateTimeOffset.UtcNow);
```

`ResourceResponse.Headers` must hold one entry per `Set-Cookie` header.

A host reads, sets and deletes cookies with every attribute through `GetAllCookies`, `Add`, `Remove`, `RemoveWhere`, `ClearDomain`, `Clear` and `Cookie.AppliesTo`. `Add` trusts the caller: it refuses only what would corrupt a header. A cookie for a domain and its subdomains has `HostOnly = false` and a `Domain` without a leading dot. `Changed` is raised on the thread that made the change.

## `cookieStore`

The Cookie Store API is over the same jar and follows the rules of `document.cookie`: `HttpOnly` cookies are never listed, replaced or announced, and a cross-site frame has only partitioned cookies unless the jar allows third-party ones. As for `document.cookie`, a cross-site frame reads, writes and hears of `SameSite=None` cookies only. What `set` writes is always `Secure`. A write over an `HttpOnly` cookie, a `SameSite` cookie from a cross-site frame (which every `delete` there is) and an unpartitioned one where third-party cookies are blocked reject with a `TypeError`. `change` fires for what the document can see of anything stored or removed in the jar, whoever did it: script here or in another document, a response or the host. Writing a cookie with the value and attributes it already has fires nothing, and neither does a cookie that merely expires. A document kept for going back to hears of the changes made meanwhile when it is shown again, after `pageshow`; the last 256 writes it can see are held. A sandboxed document without an origin hears of nothing.

A page served over plain `http` (other than loopback) has no `cookieStore`. A document made from `about:blank` or `srcdoc` sees no cookies, as with its `document.cookie`. `delete(name)` removes both the partitioned and the unpartitioned cookie of that name. The service worker parts (`CookieStoreManager`, `cookiechange`) are not there.

## Who applies cookies

`WebHost.CookieHandling`:

- `Engine` (default): the engine adds `Cookie` before the resolver is called and stores `Set-Cookie` from the response. The resolver must not handle cookies itself (with `HttpClient`, `UseCookies = false`).
- `Resolver`: the engine leaves requests alone. The resolver calls `AttachCookies` and `StoreCookies` on every hop, including the redirects it follows.

Either way the engine sets `ResourceRequest.TopLevelUrl`, which decides `SameSite` and partitioning. A request without it takes the initiator's origin as the top level; a request with neither is first-party. For a navigation the user started, leave both unset.

WebSocket handshakes call `IResourceResolver.ConnectWebSocketAsync(ResourceRequest, ...)`. A resolver that wraps another should pass it on; the default implementation drops the headers, and with them the cookies.

## Persistence

`CookiePersistence.LoadAsync` and `SaveAsync` keep the jar in the host's `IStorageResolver` at `(StorageKind.Other, "cookies")`; `Export` and `Import` work on bytes. Nothing is saved unless the host asks. Session cookies are saved too.

## Behaviour

- A cookie without `SameSite` is `Lax`. There is no two-minute allowance for cross-site `POST`.
- Unpartitioned third-party cookies are blocked by default. `CookieJarOptions.ThirdParty = ThirdPartyCookiePolicy.Allow` sends and stores them under the `SameSite` rules (in requests and in `document.cookie`, so a cross-site frame has `SameSite=None` cookies only), which sites that sign in through another site may need.
- Sites are schemeful; `ws` and `wss` count as `http` and `https`.
- `Secure` cookies are accepted over `http` from loopback hosts.
- Name plus value up to 4096 bytes, lifetime up to 400 days, 180 cookies per domain and 3000 in all, least recently used first out.
- The prefixes `__Secure-`, `__Host-`, `__Http-` and `__Host-Http-` are enforced.

## Not done

- The first document request of `HeadlessPage.Load` does not go through the jar.
- `SameSite` looks at the initiator and top level, not at the sites a redirect chain passed through.
- `Set-Cookie` on a WebSocket handshake response is not stored.
- There are no frames: the top-level document of a request is the document itself.

## Web platform tests

`cookies/` at the pinned revision: 301 of 736 subtests pass and 18 of 73 files pass fully (16 more files need the WPT server and are not run). The runner answers the few Python handlers the tests need. The rest fail for these reasons:

| Cause | Where |
|---|---|
| No `iframe` documents (the tests read cookies back through one, mostly timing out) | most of `attributes/`, `name/`, `value/`, `path/`, `size/`, `encoding/`, `samesite/iframe*`, `schemeful-same-site/`, `partitioned-cookies/` |
| No navigation, form submission or `window.open` | `samesite/form-*`, `window-open*`, `setcookie-*` |
| Third-party cookies blocked by default | `samesite-none-secure/`, `samesite/multiple-samesite-attributes`, two subtests of `prefix/__secure.header.https` |
| No service workers | `path/match-percent-encoded` |
| No sandboxed or `about:blank` frames | `samesite/about-blank-*`, `samesite/sandbox-*` |

## Storage Access API

`document.hasStorageAccess()` and `requestStorageAccess()` answer what the jar does, and nobody is asked. A top-level or first-party document has access, as has every document under `ThirdPartyCookiePolicy.Allow`. A third-party document is refused with `NotAllowedError`, so the jar holds no grants; this includes a frame of the page's own site inside a frame of another site. There is no `storage-access` permissions policy.
