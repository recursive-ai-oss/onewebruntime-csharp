namespace RecursiveAI.OneWebRuntime.Generators;

/// <summary>Shared separator arrays, so Split calls do not allocate a new array each time.</summary>
internal static class Seps
{
    public static readonly char[] Slash = { '/' };
    public static readonly char[] Dot = { '.' };
    public static readonly char[] Semicolon = { ';' };
    public static readonly char[] EntrySeparators = { ';', ',' };
    public static readonly char[] Underscore = { '_' };
    public static readonly char[] Dash = { '-', '_', ' ', '.', '/', ':', '@' };
}
