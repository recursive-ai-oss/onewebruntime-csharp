using System;

namespace RecursiveAI.OneWebRuntime.Html;

/// <summary>
/// The reflected attributes of <c>HTMLScriptElement</c> (HTML §4.12.1). What a script element does when it is inserted lives in
/// <see cref="ScriptElements"/>.
/// </summary>
public partial class HTMLScriptElement
{
    /// <summary>HTML "force async": true for a script made by the DOM until <see cref="Async"/> is set or the <c>async</c> attribute changes.</summary>
    internal bool ForceAsync { get; set; } = true;

    /// <summary>The <c>type</c> content attribute (reflected; empty when absent).</summary>
    public virtual partial string Type
    {
        get => GetAttribute("type") ?? "";
        set => Reflect("type", value);
    }

    /// <summary>The <c>nomodule</c> boolean attribute.</summary>
    public virtual partial bool NoModule
    {
        get => HasAttribute("nomodule");
        set => ToggleAttribute("nomodule", value);
    }

    /// <summary>
    /// HTML "async" IDL attribute: the getter is true while force async is set, else it reflects the <c>async</c> attribute; the setter
    /// clears force async and reflects the attribute.
    /// </summary>
    public virtual partial bool Async
    {
        get => ForceAsync || HasAttribute("async");
        set
        {
            ForceAsync = false;
            ToggleAttribute("async", value);
        }
    }

    /// <summary>The <c>defer</c> boolean attribute.</summary>
    public virtual partial bool Defer
    {
        get => HasAttribute("defer");
        set => ToggleAttribute("defer", value);
    }

    /// <summary>The <c>crossorigin</c> attribute, limited to known values: <c>anonymous</c> or <c>use-credentials</c>, null when absent (an invalid value reads as <c>anonymous</c>).</summary>
    public virtual partial string? CrossOrigin
    {
        get => GetAttribute("crossorigin") is { } v ? (v.Equals("use-credentials", StringComparison.OrdinalIgnoreCase) ? "use-credentials" : "anonymous") : null;
        set
        {
            if (value is null)
            {
                RemoveAttribute("crossorigin");
            }
            else
            {
                Reflect("crossorigin", value);
            }
        }
    }

    /// <summary>The <c>referrerpolicy</c> attribute, limited to known values (empty when absent or unknown).</summary>
    public virtual partial string ReferrerPolicy
    {
        get
        {
            string v = (GetAttribute("referrerpolicy") ?? "").ToLowerInvariant();
            return v is "no-referrer" or "no-referrer-when-downgrade" or "same-origin" or "origin" or "strict-origin" or "origin-when-cross-origin" or "strict-origin-when-cross-origin" or "unsafe-url" ? v : "";
        }
        set => Reflect("referrerpolicy", value);
    }

    /// <summary>The <c>integrity</c> attribute (reflected).</summary>
    public virtual partial string Integrity
    {
        get => GetAttribute("integrity") ?? "";
        set => Reflect("integrity", value);
    }

    /// <summary>The <c>fetchpriority</c> attribute, limited to <c>high</c>, <c>low</c> or <c>auto</c> (the default).</summary>
    public virtual partial string FetchPriority
    {
        get => (GetAttribute("fetchpriority") ?? "").ToLowerInvariant() is var v && (v == "high" || v == "low") ? v : "auto";
        set => Reflect("fetchpriority", value);
    }

    /// <summary>The obsolete <c>charset</c> attribute (reflected).</summary>
    public virtual partial string Charset
    {
        get => GetAttribute("charset") ?? "";
        set => Reflect("charset", value);
    }

    /// <summary>The obsolete <c>event</c> attribute (reflected).</summary>
    public virtual partial string Event
    {
        get => GetAttribute("event") ?? "";
        set => Reflect("event", value);
    }

    /// <summary>The obsolete <c>for</c> attribute (reflected as <c>htmlFor</c>).</summary>
    public virtual partial string HtmlFor
    {
        get => GetAttribute("for") ?? "";
        set => Reflect("for", value);
    }

    /// <summary>HTML <c>HTMLScriptElement.supports(type)</c>: true for <c>classic</c>, <c>module</c> and <c>importmap</c>.</summary>
    /// <param name="type">The script type to ask about.</param>
    public static partial bool Supports(string type)
    {
        ArgumentNullException.ThrowIfNull(type);
        return type is "classic" or "module" or "importmap";
    }

    // Element.setAttribute is not part of the generated surface yet (its TrustedHTML union is outside the generated groups), so string
    // reflection waits for the DOM's attribute setter.
    private static void Reflect(string attribute, string value) =>
        throw PlatformMemberNotImplementedException.For("Element.SetAttribute (reflecting '" + attribute + "'; value '" + value + "')");
}
