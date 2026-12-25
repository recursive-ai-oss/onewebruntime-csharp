using System;
using System.Collections.Generic;
using RecursiveAI.OneWebRuntime.Hosting;

namespace RecursiveAI.OneWebRuntime.Navigation;

/// <summary>
/// A document's Permissions Policy as far as its <c>Permissions-Policy</c> headers, those of the documents around it and the <c>allow</c>
/// attributes of its frames say, taken when the document was made. It does not change and may be read from any thread. A host asks it what a
/// request of the document may carry (the client hints features <c>ch-ua</c>, <c>ch-ua-model</c> and so on).
/// </summary>
public sealed class DocumentFeaturePolicy
{
    private static readonly Dictionary<string, IReadOnlyList<string>> None = [];

    private readonly IReadOnlyDictionary<string, IReadOnlyList<string>> _declared;
    private readonly DocumentFeaturePolicy? _parent;
    private readonly string? _allow;
    private readonly string _sourceOrigin;
    private readonly string _origin;

    private DocumentFeaturePolicy(string origin, IReadOnlyDictionary<string, IReadOnlyList<string>> declared, DocumentFeaturePolicy? parent, string? allow, string sourceOrigin)
    {
        _origin = origin;
        _declared = declared;
        _parent = parent;
        _allow = allow;
        _sourceOrigin = sourceOrigin;
    }

    internal static DocumentFeaturePolicy Empty(string origin) => new(origin, None, null, null, origin);

    internal DocumentFeaturePolicy WithHeaders(IEnumerable<KeyValuePair<string, string>> headers) =>
        new(_origin, Parse(headers), _parent, _allow, _sourceOrigin);

    // Places the document of a frame under its embedder's policy.
    internal static void Inherit(ScriptingContext context, Navigable navigable)
    {
        if (navigable.Parent is not { } parent || navigable.ContainerElement is not { } frame)
        {
            return;
        }

        ScriptingContext embedder = parent.ActiveContext;
        DocumentFeaturePolicy own = context.FeaturePolicy;
        context.FeaturePolicy = new(own._origin, own._declared, embedder.FeaturePolicy, frame.GetAttribute("allow"), FullscreenPolicy.SourceOrigin(frame, embedder));
    }

    /// <summary>Whether the document may use the feature.</summary>
    /// <param name="feature">The feature's name.</param>
    /// <param name="enabledEverywhere">True when the feature's default allowlist is <c>*</c>, false when it is <c>self</c>.</param>
    public bool IsEnabled(string feature, bool enabledEverywhere)
    {
        ArgumentNullException.ThrowIfNull(feature);
        if (_parent is not null)
        {
            if (!_parent.IsEnabled(feature, enabledEverywhere))
            {
                return false;
            }

            // An embedder whose header names the frame's origin has delegated to it; without a header its frame element can.
            bool inherited = _parent._declared.TryGetValue(feature, out IReadOnlyList<string>? around)
                ? FullscreenPolicy.Matches(around, _origin, _parent._origin)
                : FullscreenPolicy.ContainerAllows(_allow, feature, _origin, _sourceOrigin, _parent._origin)
                    ?? (enabledEverywhere || (_origin == _parent._origin && _origin != "null"));
            if (!inherited)
            {
                return false;
            }
        }

        return !_declared.TryGetValue(feature, out IReadOnlyList<string>? list) || FullscreenPolicy.Matches(list, _origin, _origin);
    }

    /// <summary>Whether the document may give the feature to a request for <paramref name="targetOrigin"/>.</summary>
    /// <param name="feature">The feature's name.</param>
    /// <param name="enabledEverywhere">True when the feature's default allowlist is <c>*</c>.</param>
    /// <param name="targetOrigin">The origin the request goes to.</param>
    public bool Allows(string feature, bool enabledEverywhere, string targetOrigin)
    {
        ArgumentNullException.ThrowIfNull(targetOrigin);
        return IsEnabled(feature, enabledEverywhere)
            && (_declared.TryGetValue(feature, out IReadOnlyList<string>? list)
                ? FullscreenPolicy.Matches(list, targetOrigin, _origin)
                : enabledEverywhere || targetOrigin == _origin);
    }

    // The allowlists the headers declare (a structured-field dictionary; the last member of a name wins).
    internal static Dictionary<string, IReadOnlyList<string>> Parse(IEnumerable<KeyValuePair<string, string>> headers)
    {
        var declared = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
        foreach (KeyValuePair<string, string> header in headers)
        {
            if (!header.Key.Equals("Permissions-Policy", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            int start = 0, depth = 0;
            bool quoted = false;
            string value = header.Value;
            for (int i = 0; i <= value.Length; i++)
            {
                char c = i < value.Length ? value[i] : ',';
                if (c == '"')
                {
                    quoted = !quoted;
                }
                else if (!quoted && c == '(')
                {
                    depth++;
                }
                else if (!quoted && c == ')')
                {
                    depth--;
                }
                else if (c == ',' && (i == value.Length || (!quoted && depth <= 0)))
                {
                    string member = value[start..i].Trim();
                    start = i + 1;
                    if (member.IndexOf('=') is > 0 and var equals)
                    {
                        string list = member[(equals + 1)..].Split(';')[0].Trim().Trim('(', ')');
                        declared[member[..equals]] = list.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                    }
                }
            }
        }

        return declared;
    }
}
