// The value of a trusted type is what its stringifier gives (Trusted Types §2.2), and .NET code reads it with ToString(), which must not
// throw; the generator does not forward stringifiers.
namespace RecursiveAI.OneWebRuntime.TrustedTypes;

public partial class TrustedHTML
{
    /// <summary>The page's string value of the object.</summary>
    public override partial string ToString() => Js.ToStr(Js.Invoke(this, "toString", System.Array.Empty<object?>()));
}

public partial class TrustedScript
{
    /// <summary>The page's string value of the object.</summary>
    public override partial string ToString() => Js.ToStr(Js.Invoke(this, "toString", System.Array.Empty<object?>()));
}

public partial class TrustedScriptURL
{
    /// <summary>The page's string value of the object.</summary>
    public override partial string ToString() => Js.ToStr(Js.Invoke(this, "toString", System.Array.Empty<object?>()));
}
