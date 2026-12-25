using System;
using System.Collections.Generic;
using RecursiveAI.OneWebRuntime.Dom;

namespace RecursiveAI.OneWebRuntime.TrustedTypes
{
    /// <summary>
    /// <c>TrustedTypePolicyFactory</c> (Trusted Types): policies and the values they make. Nothing enforces them, so every sink also takes
    /// a plain string, and the default policy is never asked. A trusted value reaches a sink as its string.
    /// </summary>
    public partial class TrustedTypePolicyFactory
    {
        internal static TrustedTypePolicyFactory Make() => new();

        private TrustedTypePolicy? _default;
        private TrustedHTML? _emptyHtml;
        private TrustedScript? _emptyScript;

        /// <summary><c>createPolicy(policyName, policyOptions)</c>.</summary>
        /// <exception cref="ArgumentException">A second policy named <c>default</c>.</exception>
        public virtual partial TrustedTypePolicy CreatePolicy(string policyName, TrustedTypePolicyOptions? policyOptions)
        {
            ArgumentNullException.ThrowIfNull(policyName);
            if (policyName == "default" && _default is not null)
            {
                throw WebErrors.TypeError("A policy named 'default' exists already.");
            }

            var policy = new TrustedTypePolicy(policyName, policyOptions ?? new TrustedTypePolicyOptions());
            if (policyName == "default")
            {
                _default = policy;
            }

            return policy;
        }

        /// <summary><c>defaultPolicy</c>: the policy named <c>default</c>.</summary>
        public virtual partial TrustedTypePolicy? DefaultPolicy => _default;

        /// <summary><c>emptyHTML</c>.</summary>
        public virtual partial TrustedHTML EmptyHTML => _emptyHtml ??= new TrustedHTML("");

        /// <summary><c>emptyScript</c>. The script engine's <c>eval</c> does not run a trusted value, which pages use this to find out.</summary>
        public virtual partial TrustedScript EmptyScript => _emptyScript ??= new TrustedScript("");

        /// <summary><c>isHTML(value)</c>.</summary>
        public virtual partial bool IsHTML(object? value) => value is TrustedHTML;

        /// <summary><c>isScript(value)</c>.</summary>
        public virtual partial bool IsScript(object? value) => value is TrustedScript;

        /// <summary><c>isScriptURL(value)</c>.</summary>
        public virtual partial bool IsScriptURL(object? value) => value is TrustedScriptURL;

        private const string HtmlNamespace = "http://www.w3.org/1999/xhtml";
        private const string SvgNamespace = "http://www.w3.org/2000/svg";
        private const string XLinkNamespace = "http://www.w3.org/1999/xlink";

        /// <summary><c>getAttributeType(tagName, attribute, elementNs, attrNs)</c>: the trusted type the attribute takes, or null.</summary>
        public virtual partial string? GetAttributeType(string tagName, string attribute, string? elementNs, string? attrNs)
        {
            ArgumentNullException.ThrowIfNull(tagName);
            ArgumentNullException.ThrowIfNull(attribute);
            string element = Lower(tagName);
            string name = Lower(attribute);
            string space = string.IsNullOrEmpty(elementNs) ? HtmlNamespace : elementNs;
            if (string.IsNullOrEmpty(attrNs) && name.StartsWith("on", StringComparison.Ordinal) && Dom.EventHandlerNames.IsContentAttribute(name, element))
            {
                return "TrustedScript";
            }

            return (space, element, name) switch
            {
                (HtmlNamespace, "iframe", "srcdoc") when string.IsNullOrEmpty(attrNs) => "TrustedHTML",
                (HtmlNamespace, "script", "src") when string.IsNullOrEmpty(attrNs) => "TrustedScriptURL",
                (SvgNamespace, "script", "href") when string.IsNullOrEmpty(attrNs) || attrNs == XLinkNamespace => "TrustedScriptURL",
                _ => null,
            };
        }

        /// <summary><c>getPropertyType(tagName, property, elementNs)</c>: the trusted type the property takes, or null.</summary>
        public virtual partial string? GetPropertyType(string tagName, string property, string? elementNs)
        {
            ArgumentNullException.ThrowIfNull(tagName);
            ArgumentNullException.ThrowIfNull(property);
            string element = Lower(tagName);
            bool html = string.IsNullOrEmpty(elementNs) || elementNs == HtmlNamespace;
            return property switch
            {
                "innerHTML" or "outerHTML" => "TrustedHTML",
                "srcdoc" when html && element == "iframe" => "TrustedHTML",
                "src" when html && element == "script" => "TrustedScriptURL",
                "text" or "textContent" or "innerText" when html && element == "script" => "TrustedScript",
                _ => null,
            };
        }

        private static string Lower(string value) =>
            string.Create(value.Length, value, static (span, source) =>
            {
                for (int i = 0; i < span.Length; i++)
                {
                    span[i] = char.IsAsciiLetterUpper(source[i]) ? (char)(source[i] | 0x20) : source[i];
                }
            });
    }

    /// <summary><c>TrustedTypePolicy</c> (Trusted Types).</summary>
    public partial class TrustedTypePolicy
    {
        private readonly string _name = "";
        private readonly TrustedTypePolicyOptions _options = new();

        internal TrustedTypePolicy(string name, TrustedTypePolicyOptions options)
            : this()
        {
            _name = name;
            _options = options;
        }

        /// <summary><c>name</c>.</summary>
        public virtual partial string Name => _name;

        /// <summary><c>createHTML(input, ...arguments)</c>.</summary>
        public virtual partial TrustedHTML CreateHTML(string input, params IReadOnlyList<object?> arguments) =>
            new((_options.CreateHTML ?? throw Missing("createHTML"))(input, arguments) ?? "");

        /// <summary>
        /// <c>createScript(input, ...arguments)</c>: the string the policy's function returns, not a <see cref="TrustedScript"/>, because the
        /// script engine's <c>eval</c> would not run one.
        /// </summary>
        public virtual partial string CreateScript(string input, params IReadOnlyList<object?> arguments) =>
            (_options.CreateScript ?? throw Missing("createScript"))(input, arguments) ?? "";

        /// <summary><c>createScriptURL(input, ...arguments)</c>.</summary>
        public virtual partial TrustedScriptURL CreateScriptURL(string input, params IReadOnlyList<object?> arguments) =>
            new((_options.CreateScriptURL ?? throw Missing("createScriptURL"))(input, arguments) ?? "");

        private Exception Missing(string function) => WebErrors.TypeError("Policy '" + _name + "' has no '" + function + "' function.");
    }

    /// <summary><c>TrustedHTML</c> (Trusted Types).</summary>
    public partial class TrustedHTML
    {
        private readonly string _value = "";

        internal TrustedHTML(string value)
            : this() => _value = value;

        /// <summary>The string.</summary>
        public override partial string ToString() => _value;

        /// <summary><c>toJSON()</c>: the string.</summary>
        public virtual partial string ToJSON() => _value;
    }

    /// <summary><c>TrustedScript</c> (Trusted Types).</summary>
    public partial class TrustedScript
    {
        private readonly string _value = "";

        internal TrustedScript(string value)
            : this() => _value = value;

        /// <summary>The string.</summary>
        public override partial string ToString() => _value;

        /// <summary><c>toJSON()</c>: the string.</summary>
        public virtual partial string ToJSON() => _value;
    }

    /// <summary><c>TrustedScriptURL</c> (Trusted Types).</summary>
    public partial class TrustedScriptURL
    {
        private readonly string _value = "";

        internal TrustedScriptURL(string value)
            : this() => _value = value;

        /// <summary>The string.</summary>
        public override partial string ToString() => _value;

        /// <summary><c>toJSON()</c>: the string.</summary>
        public virtual partial string ToJSON() => _value;
    }
}

namespace RecursiveAI.OneWebRuntime.Html
{
    public partial class Window
    {
        private TrustedTypes.TrustedTypePolicyFactory? _trustedTypes;

        /// <summary><c>trustedTypes</c>.</summary>
        public virtual partial TrustedTypes.TrustedTypePolicyFactory TrustedTypes => _trustedTypes ??= RecursiveAI.OneWebRuntime.TrustedTypes.TrustedTypePolicyFactory.Make();
    }

    public partial class WorkerGlobalScope
    {
        private TrustedTypes.TrustedTypePolicyFactory? _trustedTypes;

        /// <summary><c>trustedTypes</c>.</summary>
        public virtual partial TrustedTypes.TrustedTypePolicyFactory TrustedTypes => _trustedTypes ??= RecursiveAI.OneWebRuntime.TrustedTypes.TrustedTypePolicyFactory.Make();
    }
}
