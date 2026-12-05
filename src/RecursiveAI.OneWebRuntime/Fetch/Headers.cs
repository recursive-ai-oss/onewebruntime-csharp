using System;
using System.Collections.Generic;

namespace RecursiveAI.OneWebRuntime.Fetch;

/// <summary>A Headers object's guard (Fetch §5.2): which changes it accepts.</summary>
internal enum HeadersGuard
{
    /// <summary>Everything goes.</summary>
    None,

    /// <summary>Request headers: forbidden request-header names are ignored.</summary>
    Request,

    /// <summary>Request headers of a no-cors request: only no-CORS-safelisted headers are accepted.</summary>
    RequestNoCors,

    /// <summary>Response headers: forbidden response-header names are ignored.</summary>
    Response,

    /// <summary>Nothing may change; every mutation throws a <c>TypeError</c>.</summary>
    Immutable,
}

/// <summary>
/// Behaviour of <c>Headers</c> (Fetch Standard §5.2). The object shows a header list that a <see cref="Request"/> or
/// <see cref="Response"/> may share, and enforces its guard on every change. Values are byte strings: a code unit above U+00FF is a
/// <c>TypeError</c>.
/// </summary>
public partial class Headers
{
    private HeaderList _list = new();
    private HeadersGuard _guard = HeadersGuard.None;

    /// <summary>A Headers object over an existing list, as a request or response exposes it.</summary>
    internal Headers(HeaderList list, HeadersGuard guard)
        : this(default(InheritanceToken))
    {
        _list = list;
        _guard = guard;
    }

    /// <summary>The header list this object shows.</summary>
    internal HeaderList List => _list;

    /// <summary>The guard.</summary>
    internal HeadersGuard Guard
    {
        get => _guard;
        set => _guard = value;
    }

    // Fetch §5.2 constructor: guard none, then "fill" with the init.
    private partial void Construct(Union<IReadOnlyList<IReadOnlyList<string>>, IReadOnlyDictionary<string, string>>? init)
    {
        _list = new HeaderList();
        _guard = HeadersGuard.None;
        if (init is { } value)
        {
            Fill(this, value);
        }
    }

    /// <summary>Fetch "fill": appends each pair of a sequence of pairs or each entry of a record.</summary>
    internal static void Fill(Headers headers, Union<IReadOnlyList<IReadOnlyList<string>>, IReadOnlyDictionary<string, string>> init)
    {
        if (init.Is1)
        {
            foreach (IReadOnlyList<string> pair in init.As1())
            {
                if (pair.Count != 2)
                {
                    throw WebErrors.TypeError("Headers: each header pair must have exactly two items (a name and a value), not " + pair.Count);
                }

                headers.Append(pair[0], pair[1]);
            }
        }
        else if (init.Is2)
        {
            foreach (KeyValuePair<string, string> entry in init.As2())
            {
                headers.Append(entry.Key, entry.Value);
            }
        }
    }

    /// <summary>Appends a value (Fetch §5.2 <c>append</c>).</summary>
    /// <exception cref="ArgumentException">A <c>TypeError</c>: a name that is not a token, a value that is not a valid header value, or an immutable guard.</exception>
    public virtual partial void Append(string name, string value)
    {
        value = HeaderRules.Normalize(CheckByteString(value, "value"));
        if (!PrepareChange(name, value))
        {
            return;
        }

        if (_guard == HeadersGuard.RequestNoCors)
        {
            string? temporary = _list.Get(name);
            temporary = temporary is null ? value : temporary + ", " + value;
            if (!HeaderRules.IsNoCorsSafelistedRequestHeader(name, temporary))
            {
                return;
            }
        }

        _list.Append(name, value);
    }

    /// <summary>Removes every header with the name (<c>delete</c>).</summary>
    public virtual partial void Delete(string name)
    {
        if (!IsToken(name))
        {
            throw WebErrors.TypeError("Headers.delete: \"" + Show(name) + "\" is not a valid header name");
        }

        if (_guard == HeadersGuard.Immutable)
        {
            throw WebErrors.TypeError("Headers.delete: the headers are immutable");
        }

        if (_guard == HeadersGuard.Request && HeaderRules.IsForbiddenRequestHeader(name, ""))
        {
            return;
        }

        if (_guard == HeadersGuard.RequestNoCors && !HeaderRules.IsNoCorsSafelistedRequestHeader(name, ""))
        {
            return;
        }

        if (_guard == HeadersGuard.Response && HeaderRules.IsForbiddenResponseHeaderName(name))
        {
            return;
        }

        _list.Delete(name);
    }

    /// <summary>The values of the header joined by a comma and a space, or null (<c>get</c>).</summary>
    public virtual partial string? Get(string name)
    {
        CheckName(name, "get");
        return _list.Get(name);
    }

    /// <summary>The values of every <c>Set-Cookie</c> header, one entry each (<c>getSetCookie</c>).</summary>
    public virtual partial IReadOnlyList<string> GetSetCookie()
    {
        List<string> result = [];
        foreach (KeyValuePair<string, string> p in _list.Items)
        {
            if (string.Equals(p.Key, "set-cookie", StringComparison.OrdinalIgnoreCase))
            {
                result.Add(p.Value);
            }
        }

        return result;
    }

    /// <summary>Whether a header with the name exists (<c>has</c>).</summary>
    public virtual partial bool Has(string name)
    {
        CheckName(name, "has");
        return _list.Contains(name);
    }

    /// <summary>Replaces the header's values with one (<c>set</c>).</summary>
    public virtual partial void Set(string name, string value)
    {
        value = HeaderRules.Normalize(CheckByteString(value, "value"));
        if (!PrepareChange(name, value))
        {
            return;
        }

        if (_guard == HeadersGuard.RequestNoCors && !HeaderRules.IsNoCorsSafelistedRequestHeader(name, value))
        {
            return;
        }

        _list.Set(name, value);
    }

    /// <summary>Enumerates the pairs sorted by lower-cased name with the values of one name combined; <c>Set-Cookie</c> values stay separate (Fetch "iterate" a Headers object).</summary>
    public virtual partial IEnumerator<KeyValuePair<string, string>> GetEnumerator()
    {
        // Fetch "iterate": the pair at each index of the sorted view as it is now, so pairs added while iterating are visited (observed in Chrome).
        HeaderList list = _list;
        int version = list.Version;
        List<KeyValuePair<string, string>> view = list.SortAndCombine();
        for (int i = 0; ; i++)
        {
            if (list.Version != version)
            {
                version = list.Version;
                view = list.SortAndCombine();
            }

            if (i >= view.Count)
            {
                yield break;
            }

            yield return view[i];
        }
    }

    // The steps shared by append and set: validate name and value, apply the guard. Returns false when the change is to be ignored.
    private bool PrepareChange(string name, string value)
    {
        if (!IsToken(name))
        {
            throw WebErrors.TypeError("Headers: \"" + Show(name) + "\" is not a valid header name");
        }

        if (!HeaderRules.IsValidValue(value))
        {
            throw WebErrors.TypeError("Headers: the value of \"" + Show(name) + "\" is not a valid header value");
        }

        if (_guard == HeadersGuard.Immutable)
        {
            throw WebErrors.TypeError("Headers: the headers are immutable");
        }

        if (_guard == HeadersGuard.Request && HeaderRules.IsForbiddenRequestHeader(name, value))
        {
            return false;
        }

        if (_guard == HeadersGuard.Response && HeaderRules.IsForbiddenResponseHeaderName(name))
        {
            return false;
        }

        return true;
    }

    private static void CheckName(string name, string member)
    {
        if (!IsToken(name))
        {
            throw WebErrors.TypeError("Headers." + member + ": \"" + Show(name) + "\" is not a valid header name");
        }
    }

    private static bool IsToken(string name) => name.Length <= HeaderRules.MaxLength && HeaderRules.IsToken(name);

    private static string CheckByteString(string value, string what)
    {
        if (!HeaderRules.IsByteString(value))
        {
            throw WebErrors.TypeError("Headers: the " + what + " contains a character outside of the Latin-1 range");
        }

        return value;
    }

    private static string Show(string s) => s.Length > 64 ? s[..64] + "..." : s;
}
