namespace RecursiveAI.OneWebRuntime;

/// <summary>
/// Passed to the protected constructor of a generated class whose interface also has a public parameterless constructor, so the two
/// differ. Hand-written code never needs it: chain constructors with <c>: this()</c> to the generated protected constructor of your own
/// class, which supplies the token to its parent.
/// </summary>
public readonly struct InheritanceToken
{
}
