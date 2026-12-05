using System;

namespace RecursiveAI.OneWebRuntime;

/// <summary>
/// Thrown by a generated member that no hand-written code implements yet. The generated surface covers more of the web platform than
/// the engine implements; calling a member whose behaviour is missing fails loudly with the member's name instead of returning a made-up value.
/// </summary>
public sealed class PlatformMemberNotImplementedException : NotImplementedException
{
    /// <summary>Creates the exception for a member.</summary>
    /// <param name="member">The C# member, such as <c>Node.NodeName</c>.</param>
    public PlatformMemberNotImplementedException(string member)
        : base(member + " is not implemented.")
    {
        Member = member;
    }

    /// <summary>Creates the exception with no member name.</summary>
    public PlatformMemberNotImplementedException()
        : this("(unknown member)")
    {
    }

    /// <summary>Creates the exception with a message.</summary>
    /// <param name="message">The message.</param>
    /// <param name="innerException">The cause.</param>
    public PlatformMemberNotImplementedException(string message, Exception innerException)
        : base(message, innerException)
    {
        Member = message;
    }

    /// <summary>The C# member that has no implementation, such as <c>Node.NodeName</c>.</summary>
    public string Member { get; } = "";

    /// <summary>Creates the exception for <paramref name="member"/>; generated stubs write <c>throw PlatformMemberNotImplementedException.For("Node.NodeName")</c>.</summary>
    /// <param name="member">The C# member.</param>
    public static PlatformMemberNotImplementedException For(string member) => new(member);
}
