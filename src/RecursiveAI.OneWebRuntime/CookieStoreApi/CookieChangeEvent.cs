using System;
using System.Collections.Generic;
using RecursiveAI.OneHtml.Events;

namespace RecursiveAI.OneWebRuntime.CookieStoreApi;

/// <summary><c>CookieChangeEvent</c> (Cookie Store API): the <c>change</c> event of <c>cookieStore</c>.</summary>
public partial class CookieChangeEvent
{
    private IReadOnlyList<CookieListItem> _changed = [];
    private IReadOnlyList<CookieListItem> _deleted = [];

    private partial void Construct(string type, CookieChangeEventInit? eventInitDict)
    {
        ArgumentNullException.ThrowIfNull(type);
        Inner = new DomEvent(type, eventInitDict?.Bubbles ?? false, eventInitDict?.Cancelable ?? false, eventInitDict?.Composed ?? false);
        Inner.HostData = this;
        _changed = eventInitDict?.Changed ?? [];
        _deleted = eventInitDict?.Deleted ?? [];
    }

    /// <summary>Implements <c>changed</c>: the cookies that were stored.</summary>
    public virtual partial IReadOnlyList<CookieListItem> Changed => _changed;

    /// <summary>Implements <c>deleted</c>: the cookies that are gone; only their names are given.</summary>
    public virtual partial IReadOnlyList<CookieListItem> Deleted => _deleted;
}
