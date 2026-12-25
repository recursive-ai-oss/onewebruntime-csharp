using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using RecursiveAI.OneWebRuntime.Html;
using System.Threading.Tasks;
using RecursiveAI.OneWebRuntime.Cookies;
using RecursiveAI.OneWebRuntime.Dom;
using RecursiveAI.OneWebRuntime.Hosting;

namespace RecursiveAI.OneWebRuntime.CookieStoreApi
{
    /// <summary>
    /// <c>cookieStore</c> (Cookie Store API): the cookies of the host's <see cref="CookieJar"/> as script of the document sees them, by the
    /// rules of <c>document.cookie</c>: <c>HttpOnly</c> cookies are never shown or changed, and a cross-site frame has only partitioned cookies
    /// unless the jar allows third-party ones. The <c>change</c> event tells of cookies stored or removed by anyone: this script, another
    /// document, a response or the host. Members are called on the event-loop thread.
    /// </summary>
    public partial class CookieStore
    {
        // RFC 6265bis: the most a name and value together, and an attribute's value, may take.
        private const int MaxNameValueBytes = 4096;
        private const int MaxAttributeBytes = 1024;

        private ScriptingContext _context = null!;
        private Action<IReadOnlyList<CookieChange>>? _listener;

        internal CookieStore(ScriptingContext context)
            : this()
        {
            _context = context;
            _listener = Changed;
            context.Host.Cookies.CookiesChanged += _listener;
        }

        // Changes made while the document is left and kept for going back to: it hears of them when it is shown again, after pageshow.
        private const int MaxHeldChanges = 256;
        private readonly List<IReadOnlyList<CookieChange>> _held = [];
        private CookieContext? _heldFor;

        // The jar may be changed on any thread; queuing a task is safe from all of them.
        private void Changed(IReadOnlyList<CookieChange> changes)
        {
            lock (_held)
            {
                if (_heldFor is { } context)
                {
                    // Only what the page can be told of takes a place: other changes must not push its own out.
                    changes = [.. changes.Where(change => _context.Host.Cookies.ScriptSees(change.Cookie, _context.CreationUrl, context))];
                    if (changes.Count == 0)
                    {
                        return;
                    }

                    // The oldest give way: a page left for long must not grow without bound.
                    if (_held.Count == MaxHeldChanges)
                    {
                        _held.RemoveAt(0);
                    }

                    _held.Add(changes);
                    return;
                }

                Queue(changes);
            }
        }

        private void Queue(IReadOnlyList<CookieChange> changes) => _context.Loop.QueueTask(TaskSource.DomManipulation, () => Tell(changes));

        internal void Suspend()
        {
            // Read here, on the event-loop thread: the jar tells of changes on any thread.
            CookieContext context = ScriptContext(_context.CreationUrl);
            lock (_held)
            {
                _heldFor = context;
            }
        }

        internal void Resume()
        {
            lock (_held)
            {
                _heldFor = null;
                _held.ForEach(Queue);
                _held.Clear();
            }
        }

        // The jar outlives the document.
        internal void Release()
        {
            _context.Host.Cookies.CookiesChanged -= _listener;
            _listener = null;
        }

        /// <summary><c>get(name)</c>: the first cookie of that name, or null.</summary>
        /// <exception cref="DomException"><c>SecurityError</c> when the document's origin is opaque (the task fails).</exception>
        public virtual partial Task<CookieListItem?> Get(string name)
        {
            ArgumentNullException.ThrowIfNull(name);
            return Refusal() is { } refusal ? Task.FromException<CookieListItem?>(refusal) : Task.FromResult(First(Query(_context.CreationUrl, name)));
        }

        /// <summary><c>get(options)</c>: the first cookie the options select, or null. At least one option has to be given.</summary>
        /// <exception cref="ArgumentException">No option, or a <c>url</c> that is not the document's (the task fails; a <c>TypeError</c> in script).</exception>
        /// <exception cref="DomException"><c>SecurityError</c> when the document's origin is opaque (the task fails).</exception>
        public virtual partial Task<CookieListItem?> Get(CookieStoreGetOptions? options)
        {
            if (Refusal() is { } refusal)
            {
                return Task.FromException<CookieListItem?>(refusal);
            }

            if (options is null || (options.Name is null && options.Url is null))
            {
                return Task.FromException<CookieListItem?>(WebErrors.TypeError("CookieStore.get needs a name or a url."));
            }

            return TargetOf(options) is { } url
                ? Task.FromResult(First(Query(url, options.Name)))
                : Task.FromException<CookieListItem?>(NotTheDocument());
        }

        /// <summary><c>getAll(name)</c>: every cookie of that name.</summary>
        /// <exception cref="DomException"><c>SecurityError</c> when the document's origin is opaque (the task fails).</exception>
        public virtual partial Task<IReadOnlyList<CookieListItem>> GetAll(string name)
        {
            ArgumentNullException.ThrowIfNull(name);
            return Refusal() is { } refusal ? Task.FromException<IReadOnlyList<CookieListItem>>(refusal) : Task.FromResult(Query(_context.CreationUrl, name));
        }

        /// <summary><c>getAll(options)</c>: every cookie the options select; all of the document's without any.</summary>
        /// <exception cref="ArgumentException">A <c>url</c> that is not the document's (the task fails; a <c>TypeError</c> in script).</exception>
        /// <exception cref="DomException"><c>SecurityError</c> when the document's origin is opaque (the task fails).</exception>
        public virtual partial Task<IReadOnlyList<CookieListItem>> GetAll(CookieStoreGetOptions? options)
        {
            if (Refusal() is { } refusal)
            {
                return Task.FromException<IReadOnlyList<CookieListItem>>(refusal);
            }

            return TargetOf(options) is { } url
                ? Task.FromResult(Query(url, options?.Name))
                : Task.FromException<IReadOnlyList<CookieListItem>>(NotTheDocument());
        }

        /// <summary><c>set(name, value)</c>: stores a <c>Secure</c>, <c>SameSite=Strict</c> session cookie for the path <c>/</c>.</summary>
        /// <exception cref="ArgumentException">The cookie is not one that can be written (the task fails; a <c>TypeError</c> in script).</exception>
        /// <exception cref="DomException"><c>SecurityError</c> when the document's origin is opaque (the task fails).</exception>
        public virtual partial Task Set(string name, string value)
        {
            ArgumentNullException.ThrowIfNull(name);
            ArgumentNullException.ThrowIfNull(value);
            return Refusal() is { } refusal
                ? Task.FromException(refusal)
                : Done(Write(name, value, null, null, "/", CookieSameSite.Strict, partitioned: false, null));
        }

        /// <summary><c>set(options)</c>: stores a <c>Secure</c> cookie. A write over an <c>HttpOnly</c> cookie, a <c>SameSite</c> cookie from a
        /// cross-site frame and an unpartitioned one where third-party cookies are blocked fail; another cookie the jar's rules ignore does not.</summary>
        /// <exception cref="ArgumentException">The cookie is not one that can be written (the task fails; a <c>TypeError</c> in script).</exception>
        /// <exception cref="DomException"><c>SecurityError</c> when the document's origin is opaque (the task fails).</exception>
        public virtual partial Task Set(CookieInit options)
        {
            ArgumentNullException.ThrowIfNull(options);
            return Refusal() is { } refusal
                ? Task.FromException(refusal)
                : Done(Write(options.Name, options.Value, options.Expires, options.Domain, options.Path, options.SameSite, options.Partitioned, options.MaxAge));
        }

        /// <summary><c>delete(name)</c>: removes the cookie of that name for the path <c>/</c> of this host, partitioned or not.</summary>
        /// <exception cref="ArgumentException">The name is not one that can be written (the task fails; a <c>TypeError</c> in script).</exception>
        /// <exception cref="DomException"><c>SecurityError</c> when the document's origin is opaque (the task fails).</exception>
        public virtual partial Task Delete(string name)
        {
            ArgumentNullException.ThrowIfNull(name);
            return Refusal() is { } refusal
                ? Task.FromException(refusal)
                : Done(Remove(name, null, "/", partitioned: false) && Remove(name, null, "/", partitioned: true));
        }

        /// <summary><c>delete(options)</c>: removes the cookie the options name.</summary>
        /// <exception cref="ArgumentException">The cookie is not one that can be written (the task fails; a <c>TypeError</c> in script).</exception>
        /// <exception cref="DomException"><c>SecurityError</c> when the document's origin is opaque (the task fails).</exception>
        public virtual partial Task Delete(CookieStoreDeleteOptions options)
        {
            ArgumentNullException.ThrowIfNull(options);
            return Refusal() is { } refusal
                ? Task.FromException(refusal)
                : Done(Remove(options.Name, options.Domain, options.Path, options.Partitioned));
        }

        private static CookieListItem? First(IReadOnlyList<CookieListItem> cookies) => cookies.Count > 0 ? cookies[0] : null;

        private static Task Done(bool written) =>
            written ? Task.CompletedTask : Task.FromException(WebErrors.TypeError("The cookie's name, value or attributes are not allowed."));

        private static Exception NotTheDocument() => WebErrors.TypeError("The url has to be the document's own.");

        private DomException? Refusal() => _context.OriginString == "null"
            ? new DomException("The document is sandboxed or has an opaque origin, so its cookies cannot be accessed.", "SecurityError")
            : null;

        // options.url has to be the address the document was made with, fragments aside.
        private Uri? TargetOf(CookieStoreGetOptions? options)
        {
            Uri own = _context.CreationUrl;
            if (options?.Url is not { } text)
            {
                return own;
            }

            return Uri.TryCreate(_context.Modules.DocumentUrl, text, out Uri? parsed)
                && parsed.GetLeftPart(UriPartial.Query) == own.GetLeftPart(UriPartial.Query)
                    ? parsed
                    : null;
        }

        private CookieContext ScriptContext(Uri url) => new() { TopLevelUrl = _context.CookieSiteUrl(url), IsHttpApi = false };

        private IReadOnlyList<CookieListItem> Query(Uri url, string? name)
        {
            string? wanted = name is null ? null : Normalize(name);
            return
            [
                .. _context.Host.Cookies.ReadForScript(url, ScriptContext(url), _context.Host.Clock.UtcNow)
                    .Where(c => wanted is null || c.Name == wanted)
                    .Select(c => new CookieListItem { Name = c.Name, Value = c.Value }),
            ];
        }

        private static string Normalize(string text) => text.Trim(' ', '\t');

        // A character that would end the name, the value or an attribute, and so change what is written.
        private static bool Breaks(string text) => text.Any(c => c == ';' || (c < 0x20 && c != '\t') || c == 0x7F);

        private static bool Prefixed(string text, string prefix) => text.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);

        private bool Remove(string name, string? domain, string path, bool partitioned) =>
            // A cookie without a name is removed by writing one with any value.
            Write(name, Normalize(name).Length == 0 ? "deleted" : string.Empty, null, domain, path, CookieSameSite.Strict, partitioned, 0);

        // Cookie Store API "set a cookie": false for its failures. The checked parts are then stored as a Set-Cookie string would be.
        private bool Write(string name, string value, double? expires, string? domain, string path, CookieSameSite sameSite, bool partitioned, long? maxAge)
        {
            name = Normalize(name);
            value = Normalize(value);
            if (Breaks(name) || Breaks(value) || name.Contains('=', StringComparison.Ordinal) || Prefixed(name, "__host-http-") || Prefixed(name, "__http-")
                || (name.Length == 0 && (value.Length == 0 || value.Contains('=', StringComparison.Ordinal)
                    || Prefixed(value, "__host-") || Prefixed(value, "__http-") || Prefixed(value, "__secure-")))
                || System.Text.Encoding.UTF8.GetByteCount(name) + System.Text.Encoding.UTF8.GetByteCount(value) > MaxNameValueBytes)
            {
                return false;
            }

            Uri url = _context.CreationUrl;
            var text = new StringBuilder(name.Length == 0 ? value : name + "=" + value);
            if (domain is not null)
            {
                if (domain.StartsWith('.') || Prefixed(name, "__host-") || Breaks(domain) || System.Text.Encoding.UTF8.GetByteCount(domain) > MaxAttributeBytes
                    || CookieJar.NormalizeDomain(domain) is not { Length: > 0 } normalized || !IsSuffixOfOrEqualTo(normalized, url))
                {
                    return false;
                }

                text.Append("; Domain=").Append(normalized);
            }

            if (expires is { } milliseconds)
            {
                if (maxAge is not null)
                {
                    return false;
                }

                // Before 1970 is as expired as 1970, and the jar caps a late date anyway.
                DateTimeOffset date = DateTimeOffset.FromUnixTimeMilliseconds((long)Math.Clamp(milliseconds, 0, 253_402_300_799_000d));
                text.Append("; Expires=").Append(date.UtcDateTime.ToString("r", CultureInfo.InvariantCulture));
            }
            else if (maxAge is { } age)
            {
                text.Append("; Max-Age=").Append(age.ToString(CultureInfo.InvariantCulture));
            }

            if (path.Length == 0)
            {
                path = CookieJar.DefaultPath(url);
            }

            if (path[0] != '/' || Breaks(path) || (path != "/" && Prefixed(name, "__host-")) || System.Text.Encoding.UTF8.GetByteCount(path) > MaxAttributeBytes)
            {
                return false;
            }

            text.Append("; Path=").Append(path).Append("; Secure; SameSite=").Append(sameSite.ToIdlString());
            if (partitioned)
            {
                text.Append("; Partitioned");
            }

            CookieContext context = ScriptContext(url);
            string? normalizedDomain = domain is null ? null : CookieJar.NormalizeDomain(domain);
            if (_context.Host.Cookies.RefusesScriptWrite(name, normalizedDomain, path, partitioned, sameSite == CookieSameSite.None, url, context, _context.Host.Clock.UtcNow))
            {
                return false;
            }

            _context.Host.Cookies.SetFromHeader(text.ToString(), url, context, _context.Host.Clock.UtcNow);
            return true;
        }

        private static bool IsSuffixOfOrEqualTo(string domain, Uri url)
        {
            string host = CookieJar.HostOf(url);
            return host == domain
                || (url.HostNameType == UriHostNameType.Dns && !PublicSuffixList.IsPublicSuffix(domain) && CookieJar.DomainMatches(host, domain, hostIsIp: false));
        }

        // Cookie Store API "process cookie changes" for this document: what it can see of them.
        private void Tell(IReadOnlyList<CookieChange> changes)
        {
            // A sandboxed document without an origin hears of nothing, as it can read nothing.
            if (Refusal() is not null)
            {
                return;
            }

            Uri url = _context.CreationUrl;
            CookieContext context = ScriptContext(url);
            var changed = new List<CookieListItem>();
            var deleted = new List<CookieListItem>();
            foreach (CookieChange change in changes)
            {
                if (_context.Host.Cookies.ScriptSees(change.Cookie, url, context))
                {
                    if (change.Deleted)
                    {
                        deleted.Add(new CookieListItem { Name = change.Cookie.Name });
                    }
                    else
                    {
                        changed.Add(new CookieListItem { Name = change.Cookie.Name, Value = change.Cookie.Value });
                    }
                }
            }

            if (changed.Count > 0 || deleted.Count > 0)
            {
                var changeEvent = new CookieChangeEvent("change", new CookieChangeEventInit { Changed = changed, Deleted = deleted });
                this.DispatchEventReportingErrors(changeEvent.Trust(), _context.Loop);
            }
        }
    }
}

namespace RecursiveAI.OneWebRuntime.Html
{
    public partial class Window
    {
        /// <summary><c>cookieStore</c> (Cookie Store API).</summary>
        public virtual partial CookieStoreApi.CookieStore CookieStore =>
            Scripting.CookieStore ??= new CookieStoreApi.CookieStore(Scripting);
    }
}

namespace RecursiveAI.OneWebRuntime.Hosting
{
    public sealed partial class ScriptingContext
    {
        // The address the document was made with: history.pushState does not change what cookieStore reads.
        internal Uri CreationUrl { get; private set; } = null!;

        internal CookieStoreApi.CookieStore? CookieStore { get; set; }
    }
}
