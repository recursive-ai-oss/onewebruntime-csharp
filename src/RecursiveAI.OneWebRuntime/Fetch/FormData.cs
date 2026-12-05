using System;
using System.Collections.Generic;
using RecursiveAI.OneWebRuntime.Files;

namespace RecursiveAI.OneWebRuntime.Fetch;

/// <summary>Behaviour of <c>FormData</c> (XMLHttpRequest Standard §5): an ordered list of entries whose values are strings or files.</summary>
public partial class FormData
{
    private List<KeyValuePair<string, Union<File, string>>> _entries = [];

    private partial void Construct(Html.HTMLFormElement? form, Html.HTMLElement? submitter)
    {
        _entries = [];
        if (form is not null)
        {
            // TODO: constructing from a form needs the form's "constructing the entry list" algorithm (HTML §4.10.21.4), which arrives with the
            // HTML form elements. Until then a form argument is rejected instead of silently producing an empty list.
            _ = submitter;
            throw new PlatformMemberNotImplementedException("FormData constructor with a form element needs the HTML form elements.");
        }
    }

    /// <summary>Appends a string entry.</summary>
    public virtual partial void Append(string name, string value) =>
        _entries.Add(new(Scrub(name), new Union<File, string>(Scrub(value))));

    /// <summary>Appends a file entry: a Blob becomes a File named <paramref name="filename"/> (default "blob").</summary>
    public virtual partial void Append(string name, Blob blobValue, string? filename) =>
        _entries.Add(new(Scrub(name), new Union<File, string>(CreateFile(blobValue, filename))));

    /// <summary>Removes every entry with the name.</summary>
    public virtual partial void Delete(string name)
    {
        name = Scrub(name);
        _entries.RemoveAll(e => e.Key == name);
    }

    /// <summary>The first value for the name, or null.</summary>
    public virtual partial Union<File, string>? Get(string name)
    {
        name = Scrub(name);
        foreach (KeyValuePair<string, Union<File, string>> e in _entries)
        {
            if (e.Key == name)
            {
                return e.Value;
            }
        }

        return null;
    }

    /// <summary>Every value for the name, in order.</summary>
    public virtual partial IReadOnlyList<Union<File, string>> GetAll(string name)
    {
        name = Scrub(name);
        List<Union<File, string>> result = [];
        foreach (KeyValuePair<string, Union<File, string>> e in _entries)
        {
            if (e.Key == name)
            {
                result.Add(e.Value);
            }
        }

        return result;
    }

    /// <summary>Whether an entry with the name exists.</summary>
    public virtual partial bool Has(string name)
    {
        name = Scrub(name);
        return _entries.Exists(e => e.Key == name);
    }

    /// <summary>Replaces the first entry with the name in place and removes the others, or appends.</summary>
    public virtual partial void Set(string name, string value) => SetEntry(Scrub(name), new Union<File, string>(Scrub(value)));

    /// <summary>Sets a file entry (see <see cref="Append(string, Blob, string?)"/>).</summary>
    public virtual partial void Set(string name, Blob blobValue, string? filename) => SetEntry(Scrub(name), new Union<File, string>(CreateFile(blobValue, filename)));

    /// <summary>Enumerates the entries in order.</summary>
    public virtual partial IEnumerator<KeyValuePair<string, Union<File, string>>> GetEnumerator()
    {
        for (int i = 0; i < _entries.Count; i++)
        {
            yield return _entries[i];
        }
    }

    private void SetEntry(string name, Union<File, string> value)
    {
        int first = _entries.FindIndex(e => e.Key == name);
        if (first < 0)
        {
            _entries.Add(new(name, value));
            return;
        }

        _entries[first] = new(name, value);
        for (int i = _entries.Count - 1; i > first; i--)
        {
            if (_entries[i].Key == name)
            {
                _entries.RemoveAt(i);
            }
        }
    }

    // XMLHttpRequest §5 "create an entry": a Blob that is not a File is wrapped in one; a File given a new name is copied under it.
    private static File CreateFile(Blob blob, string? filename)
    {
        if (blob is File file && filename is null)
        {
            return file;
        }

        string name = filename ?? (blob as File)?.Name ?? "blob";
        long lastModified = (blob as File)?.LastModified ?? WebContext.Current.Clock.UtcNow.ToUnixTimeMilliseconds();
        return new File(blob.Bytes_, Scrub(name), blob.Type, lastModified);
    }

    private static string Scrub(string s) => Url.PercentEncoding.ScrubSurrogates(s);
}
