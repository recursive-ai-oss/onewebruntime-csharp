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

- The Cookie Store API.
- `SameSite` looks at the initiator and top level, not at the sites a redirect chain passed through.
- `Set-Cookie` on a WebSocket handshake response is not stored.

## Web platform tests

`cookies/` at the pinned revision: 314 of 765 subtests pass and 21 of 73 files pass fully (16 more files need the WPT server and are not run). The runner answers the few Python handlers the tests need. The rest fail for these reasons:

| Cause | Where |
|---|---|
| The runner does not answer `test_driver` calls made in a frame. The tests' helper frame makes one, so the first case times out and the rest do not run | `attributes/`, `encoding/`, `name/`, `path/`, `size/`, `value/` |
| The runner writes the default port into the origins the tests expect (`https://oracle.test:443`), which no message's origin equals | most of `samesite/` |
| Third-party cookies are blocked by default | `samesite-none-secure/`, `samesite/multiple-samesite-attributes` |
| No service worker runs | `path/match-percent-encoded` |
| A `__Host-` cookie with no `Path` attribute, or an empty one, is accepted where the default path is `/` | `prefix/__host.explicit-path` |
| Cookies are not bound to a port or scheme | `origin-bound-cookies/` |
| Not analysed | `partitioned-cookies/`, `third-party-cookies/`, `schemeful-same-site/`, `navigated-away` |
