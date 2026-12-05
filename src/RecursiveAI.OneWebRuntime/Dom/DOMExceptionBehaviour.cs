namespace RecursiveAI.OneWebRuntime.Dom;

public partial class DOMException
{
    private string _name = "Error";
    private string _message = string.Empty;
    private DomException? _exception;

    private partial void Construct(string message, string name)
    {
        _message = message;
        _name = name;
    }

    /// <summary>The error name (Web IDL "DOMException names").</summary>
    public virtual partial string Name => _name;

    /// <summary>The message.</summary>
    public virtual partial string Message => _message;

    /// <summary>The legacy code for the name, or 0.</summary>
    public virtual partial ushort Code => DomException.CodeOf(_name);

    /// <summary>The .NET exception for this platform object: the same instance each time, whose <see cref="DomException.Value"/> is this object.</summary>
    /// <returns>The exception to throw or inspect.</returns>
    public DomException ToException() => _exception ??= new DomException(this);

    internal static DOMException CreateFor(DomException exception)
    {
        var value = new DOMException(exception.Message, exception.Name) { _exception = exception };
        return value;
    }
}
