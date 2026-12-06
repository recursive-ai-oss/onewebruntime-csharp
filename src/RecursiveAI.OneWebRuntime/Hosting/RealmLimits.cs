using RecursiveAI.OneEcma;

namespace RecursiveAI.OneWebRuntime.Hosting;

/// <summary>The engine limits of page and worker realms.</summary>
internal static class RealmLimits
{
    /// <summary>
    /// Limits for a realm that runs an application's own script. The engine counts fuel and allocation as totals over the life of a realm and
    /// never gives them back, so with its defaults (4e9 steps, 2 GiB requested) a page that simply stays open and keeps working would one day
    /// be ended by a limit that script cannot catch, however little it holds at any moment. A lifetime budget is the wrong tool for a
    /// long-lived page, so both are effectively unbounded here. A runaway task is still stopped: by <see cref="Host.WebHost.ScriptTimeout"/>
    /// (real time per task), by the host terminating the engine, and by the depth and string-length limits, which keep the engine's defaults.
    /// </summary>
    internal static EngineLimits ForApplicationScript() => new()
    {
        Fuel = 1L << 62,
        MaxAllocatedBytes = 1L << 62,
    };
}
