using System;
using RecursiveAI.OneWebRuntime.Dom;

namespace RecursiveAI.OneWebRuntime.Html;

/// <summary><c>XMLSerializer</c> (DOM Parsing and Serialization §2.2): the XML serialization of a node and its descendants.</summary>
/// <remarks>Threading: event-loop thread only.</remarks>
public partial class XMLSerializer
{
    // The object holds no state.
    private partial void Construct() => _ = GetType();

    /// <summary>Implements <c>serializeToString(root)</c>: the XML serialization with the "require well-formed" flag unset (§2.2 step 1).</summary>
    /// <param name="root">The node to serialize.</param>
    /// <returns>The markup; namespace prefixes are generated where the tree has none.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="root"/> is null.</exception>
    public virtual partial string SerializeToString(Node root)
    {
        ArgumentNullException.ThrowIfNull(root);
        // An attribute is not a node of the tree the serializer walks; it serializes to nothing (observed in Chrome).
        return root.MNode.IsNull ? string.Empty : Dom.Node.Run(() => root.MNode.SerializeToXml(false));
    }
}
