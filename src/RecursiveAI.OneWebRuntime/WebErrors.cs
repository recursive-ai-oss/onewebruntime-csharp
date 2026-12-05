using System;
using RecursiveAI.OneWebRuntime.Dom;

namespace RecursiveAI.OneWebRuntime;

/// <summary>
/// The errors the specifications' algorithms raise, in the shapes the platform uses for them: a script <c>TypeError</c> is an
/// <see cref="ArgumentException"/>, a <c>RangeError</c> an <see cref="ArgumentOutOfRangeException"/>, and a <c>DOMException</c> the
/// platform's DOM exception. Every behaviour class that is not part of the DOM unit raises its errors through here, so a change in
/// the public exception type is made in this one place.
/// </summary>
internal static class WebErrors
{
    /// <summary>A <c>TypeError</c> (Web IDL §3.2 conversion failures and the "throw a TypeError" steps).</summary>
    internal static Exception TypeError(string message) => new ArgumentException(message);

    /// <summary>A <c>RangeError</c> (the "throw a RangeError" steps).</summary>
    internal static Exception RangeError(string message) => new ArgumentOutOfRangeException(null, message);

    /// <summary>A <c>DOMException</c> with the Web IDL error name, such as <c>InvalidCharacterError</c> or <c>DataCloneError</c>.</summary>
    internal static Exception Dom(string message, string name) => new WebDomException(message, name);
}
