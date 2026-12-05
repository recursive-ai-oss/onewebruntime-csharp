using RecursiveAI.OneEcma;
using RecursiveAI.OneWebRuntime.Hosting;

namespace RecursiveAI.OneWebRuntime.Bindings;

/// <summary>
/// Where a script value is being converted: the realm, the C# member being called, its signature and the argument path
/// (<c>options.signal</c>, <c>items[2].price</c>). Errors from the conversions name all of them (Web IDL 3.2 "throw a TypeError").
/// </summary>
internal readonly struct Arg(WebRealm realm, string member, string signature, string path)
{
    public WebRealm Realm { get; } = realm;

    /// <summary>The C# member, such as <c>Node.AppendChild</c>.</summary>
    public string Member { get; } = member;

    public string Signature { get; } = signature;

    public string Path { get; } = path;

    public JsRealm Js => Realm.Js;

    /// <summary>The argument <paramref name="name"/> of this call.</summary>
    public Arg Named(string name) => new(Realm, Member, Signature, name);

    /// <summary>The dictionary member or property <paramref name="name"/> of this value.</summary>
    public Arg Sub(string name) => new(Realm, Member, Signature, Path.Length == 0 ? name : Path + "." + name);

    /// <summary>The element <paramref name="index"/> of this sequence.</summary>
    public Arg Item(int index) => new(Realm, Member, Signature, Path + "[" + index.ToString(System.Globalization.CultureInfo.InvariantCulture) + "]");

    /// <summary>The TypeError for a value that is not what the IDL type expects.</summary>
    public JsException Fail(string expected, JsValue actual, string? hint = null) =>
        JsPlatform.ArgumentType(Js, Member, Signature, Path, expected, actual, hint);

    /// <summary>The TypeError for a required argument or dictionary member that is absent.</summary>
    public JsException Missing(string expected) => JsPlatform.ArgumentMissing(Js, Member, Signature, Path, expected);
}

/// <summary>How an integer type extended attribute changes the conversion (Web IDL 3.2.4).</summary>
internal enum IntFlags
{
    None,
    EnforceRange,
    Clamp,
}
