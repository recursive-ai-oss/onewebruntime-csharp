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
    protected virtual partial string TypeCore
    {
        get => GetAttribute("type") ?? "";
        set => Reflect("type", value);
    }

    /// <summary>The <c>src</c> URL attribute (HTML §2.6.1): the resolved URL, empty when absent.</summary>
    protected virtual partial string SrcCore
    {
        get => Html.Reflect.GetUrl(this, "src");
        set => Reflect("src", value);
    }

    /// <summary>The <c>nomodule</c> boolean attribute.</summary>
    protected virtual partial bool NoModuleCore
    {
        get => HasAttribute("nomodule");
        set => ToggleAttribute("nomodule", value);
    }

    /// <summary>
    /// HTML "async" IDL attribute: the getter is true while force async is set, else it reflects the <c>async</c> attribute; the setter
    /// clears force async and reflects the attribute.
    /// </summary>
    protected virtual partial bool AsyncCore
    {
        // The loader knows what the parser made; this object may be made long after.
        get => (Ctx?.Scripting?.Scripts?.ForceAsyncOf(MNode) ?? ForceAsync) || HasAttribute("async");
        set
        {
            ForceAsync = false;
            // The loader has its own copy, and hears nothing when the attribute does not change.
            Ctx?.Scripting?.Scripts?.SetForceAsync(MNode, false);
            ToggleAttribute("async", value);
        }
    }

    /// <summary>The <c>defer</c> boolean attribute.</summary>
    protected virtual partial bool DeferCore
    {
        get => HasAttribute("defer");
        set => ToggleAttribute("defer", value);
    }

    /// <summary>The <c>crossorigin</c> attribute, limited to known values: <c>anonymous</c> or <c>use-credentials</c>, null when absent (an invalid value reads as <c>anonymous</c>).</summary>
    protected virtual partial string? CrossOriginCore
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
    protected virtual partial string ReferrerPolicyCore
    {
        get
        {
            string v = (GetAttribute("referrerpolicy") ?? "").ToLowerInvariant();
            return v is "no-referrer" or "no-referrer-when-downgrade" or "same-origin" or "origin" or "strict-origin" or "origin-when-cross-origin" or "strict-origin-when-cross-origin" or "unsafe-url" ? v : "";
        }
        set => Reflect("referrerpolicy", value);
    }

    /// <summary>The <c>integrity</c> attribute (reflected).</summary>
    protected virtual partial string IntegrityCore
    {
        get => GetAttribute("integrity") ?? "";
        set => Reflect("integrity", value);
    }

    /// <summary>The <c>fetchpriority</c> attribute, limited to <c>high</c>, <c>low</c> or <c>auto</c> (the default).</summary>
    protected virtual partial string FetchPriorityCore
    {
        get => (GetAttribute("fetchpriority") ?? "").ToLowerInvariant() is var v && (v == "high" || v == "low") ? v : "auto";
        set => Reflect("fetchpriority", value);
    }

    /// <summary>The obsolete <c>charset</c> attribute (reflected).</summary>
    protected virtual partial string CharsetCore
    {
        get => GetAttribute("charset") ?? "";
        set => Reflect("charset", value);
    }

    /// <summary>The obsolete <c>event</c> attribute (reflected).</summary>
    protected virtual partial string EventCore
    {
        get => GetAttribute("event") ?? "";
        set => Reflect("event", value);
    }

    /// <summary>The obsolete <c>for</c> attribute (reflected as <c>htmlFor</c>).</summary>
    protected virtual partial string HtmlForCore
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

    // The setters run inside the reactions bracket the generated property opens, so this is the plain content attribute write.
    private void Reflect(string attribute, string value) => SetAttribute(attribute, value);
}
