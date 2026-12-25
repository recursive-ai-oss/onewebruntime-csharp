using System;
using System.Collections.Generic;

namespace RecursiveAI.OneWebRuntime.Layout;

/// <summary>
/// One string for each image address the renderer asks about as a span. It asks at every size lookup, and a <c>data:</c> address is the whole
/// picture, so a new string each time costs as much as the picture does. Event-loop thread only.
/// </summary>
internal sealed class AddressPool
{
    // Both bounds only keep a page that goes on making new addresses from holding them all; past either one the pool starts again.
    private const int MaxEntries = 4096;
    private const int MaxCharacters = 16 * 1024 * 1024;

    private readonly HashSet<string> _strings = new(new Sampled());
    private int _characters;

    public string Get(ReadOnlySpan<char> address)
    {
        if (_strings.GetAlternateLookup<ReadOnlySpan<char>>().TryGetValue(address, out string? known))
        {
            return known;
        }

        string made = address.ToString();
        if (made.Length > MaxCharacters)
        {
            return made;
        }

        if (_strings.Count >= MaxEntries || _characters > MaxCharacters - made.Length)
        {
            _strings.Clear();
            _characters = 0;
        }

        _strings.Add(made);
        _characters += made.Length;
        return made;
    }

    // Hashes the length and both ends: hashing all of a long address at every lookup would cost more than comparing it does.
    private sealed class Sampled : IEqualityComparer<string>, IAlternateEqualityComparer<ReadOnlySpan<char>, string>
    {
        private const int Sample = 48;

        public bool Equals(string? x, string? y) => string.Equals(x, y, StringComparison.Ordinal);

        public int GetHashCode(string value) => GetHashCode(value.AsSpan());

        public bool Equals(ReadOnlySpan<char> alternate, string other) => alternate.SequenceEqual(other);

        public string Create(ReadOnlySpan<char> alternate) => alternate.ToString();

        public int GetHashCode(ReadOnlySpan<char> alternate) => alternate.Length <= 2 * Sample
            ? string.GetHashCode(alternate)
            : HashCode.Combine(alternate.Length, string.GetHashCode(alternate[..Sample]), string.GetHashCode(alternate[^Sample..]));
    }
}
