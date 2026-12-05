using RecursiveAI.OneWebRuntime.ConsoleApi;
using RecursiveAI.OneWebRuntime.Host;

namespace RecursiveAI.OneWebRuntime.Hosting;

/// <summary>
/// Passes console messages to the host's sink one at a time. A page and the workers it started run on different threads but write to one
/// host sink, which is only promised one writer at a time; every environment of a host takes the same lock, the sink itself.
/// </summary>
/// <param name="inner">The host's sink.</param>
internal sealed class SerializedConsoleSink(IConsoleSink inner) : IConsoleSink
{
    /// <inheritdoc />
    public void Write(ConsoleMessage message)
    {
        lock (inner)
        {
            inner.Write(message);
        }
    }
}
