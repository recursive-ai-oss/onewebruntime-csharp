using System;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;
using RecursiveAI.OneWebRuntime.Host;
using RecursiveAI.OneWebRuntime.Hosting;
using RecursiveAI.OneWebRuntime.Url;

namespace RecursiveAI.OneWebRuntime.Html;

/// <summary>
/// The declarative refresh of a document (HTML §4.2.5.3 "Refresh state", "shared declarative refresh steps"), from
/// <c>&lt;meta http-equiv=refresh&gt;</c> or a <c>Refresh</c> response header: the first one that parses wins, and it navigates that many
/// seconds after the document has completely loaded, replacing the history entry.
/// </summary>
internal sealed class DeclarativeRefresh : MutationHooks
{
    private const string Spaces = "\t\n\f\r ";

    private readonly ScriptingContext _context;
    private bool _declared;
    private bool _loaded;
    private TimeSpan _delay;
    private UrlRecord? _target;
    private IScheduledCallback? _wait;

    internal DeclarativeRefresh(ScriptingContext context, MutableDocument document)
    {
        _context = context;
        document.AddMutationHooks(this, "meta");
    }

    public override void InsertionSteps(MutableNode inserted)
    {
        if (inserted.IsConnected && inserted.LocalName == "meta" && inserted.Namespace == ElementNamespace.Html
            && string.Equals(inserted.GetAttribute("http-equiv"), "refresh", StringComparison.OrdinalIgnoreCase)
            && inserted.GetAttribute("content") is { Length: > 0 } content)
        {
            Declare(content);
        }
    }

    /// <summary>The document has completely loaded: the time of a refresh declared while it loaded starts now.</summary>
    internal void Loaded()
    {
        _loaded = true;
        Start();
    }

    /// <summary>Gives up the refresh that is waiting, as stopping the navigable does.</summary>
    internal void Cancel()
    {
        _target = null;
        _wait?.Dispose();
    }

    /// <summary>The shared declarative refresh steps over the value of a <c>content</c> attribute or a <c>Refresh</c> header.</summary>
    internal void Declare(string input)
    {
        if (_declared || (_context.Sandbox & RecursiveAI.OneWebRuntime.Navigation.SandboxFlags.Scripts) != 0 || !Parse(input, out double seconds, out string url))
        {
            return;
        }

        string? baseUrl = _context.DocumentObject?.BaseUrl;
        UrlRecord? record = url.Length == 0 ? _context.SessionHistory.Url : UrlParser.Parse(url, baseUrl is null ? null : UrlParser.Parse(baseUrl, null), _context.DocumentObject?.UrlEncoding);
        if (record is null || record.Scheme is "javascript")
        {
            return;
        }

        _declared = true;
        _target = record;
        _delay = TimeSpan.FromSeconds(Math.Min(seconds, int.MaxValue / 1000));
        if (_loaded)
        {
            Start();
        }
    }

    // Gives the number of seconds and the URL as written, empty when the value names none (the document's own).
    private static bool Parse(string input, out double seconds, out string url)
    {
        seconds = 0;
        url = string.Empty;
        int i = 0;
        SkipSpaces(input, ref i);
        int start = i;
        while (i < input.Length && char.IsAsciiDigit(input[i]))
        {
            seconds = (seconds * 10) + (input[i++] - '0');
        }

        if (i == start && (i >= input.Length || input[i] != '.'))
        {
            return false;
        }

        while (i < input.Length && (char.IsAsciiDigit(input[i]) || input[i] == '.'))
        {
            i++;
        }

        if (i >= input.Length)
        {
            return true;
        }

        if (input[i] is not (';' or ',') && !Spaces.Contains(input[i], StringComparison.Ordinal))
        {
            return false;
        }

        SkipSpaces(input, ref i);
        if (i < input.Length && input[i] is ';' or ',')
        {
            i++;
        }

        SkipSpaces(input, ref i);
        if (i >= input.Length)
        {
            return true;
        }

        // An optional "url=" in any case; anything that only starts like it is the URL itself.
        url = input[i..];
        if (url.StartsWith("url", StringComparison.OrdinalIgnoreCase))
        {
            int after = i + 3;
            SkipSpaces(input, ref after);
            if (after >= input.Length || input[after] != '=')
            {
                return true;
            }

            i = after + 1;
            SkipSpaces(input, ref i);
        }
        else if (url[0] is 'u' or 'U')
        {
            return true;
        }

        char quote = i < input.Length && input[i] is '"' or '\'' ? input[i++] : '\0';
        url = input[i..];
        int close = quote == '\0' ? -1 : url.IndexOf(quote, StringComparison.Ordinal);
        if (close >= 0)
        {
            url = url[..close];
        }

        return true;
    }

    private static void SkipSpaces(string input, ref int i)
    {
        while (i < input.Length && Spaces.Contains(input[i], StringComparison.Ordinal))
        {
            i++;
        }
    }

    private void Start()
    {
        if (_target is not { } target || _context.IsDiscarded)
        {
            return;
        }

        // The document's scheduler is closed when the document is discarded, so a replaced document is not kept waiting.
        _wait = _context.Environment.Scheduler!.Schedule(_delay, () => _context.Loop.QueueTask(TaskSource.DomManipulation, () =>
        {
            if (ReferenceEquals(_target, target) && !_context.IsDiscarded)
            {
                _target = null;
                _context.SessionHistory.Navigate(target, replace: true);
            }
        }));
    }
}
