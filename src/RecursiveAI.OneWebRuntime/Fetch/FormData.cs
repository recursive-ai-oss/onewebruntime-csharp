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
        if (form is null)
        {
            return;
        }
        // XMLHttpRequest §5 FormData constructor, steps 1.1-1.3: the submitter must be a submit button owned by the form.
        if (submitter is not null)
        {
            if (!Html.HTMLFormElement.IsSubmitButton(submitter))
            {
                throw new ArgumentException("The submitter is not a submit button.", nameof(submitter));
            }
            if (!ReferenceEquals(Html.Forms.FormOwner(submitter), form))
            {
                throw new Dom.WebDomException("The submitter is not owned by the form.", "NotFoundError");
            }
        }
        // Step 1.4: construct the entry list; null means the list is already being constructed (a formdata listener), an InvalidStateError.
        var built = form.ConstructEntryList(submitter) ?? throw new Dom.WebDomException("The form's entry list is being constructed.", "InvalidStateError");
        _entries = built._entries;
    }

    /// <summary>The entries as they stand, for the host's submission. A copy: later edits do not show through.</summary>
    internal IReadOnlyList<KeyValuePair<string, Union<File, string>>> Snapshot() => [.. _entries];

    /// <summary>Appends a string entry without script-visible checks (HTML §4.10.21.4 "append an entry").</summary>
    internal void AppendEntry(string name, string value) => Append(name, value);

    /// <summary>Appends a file entry.</summary>
    internal void AppendEntry(string name, File file) => _entries.Add(new(Scrub(name), new Union<File, string>(file)));

    /// <summary>Replaces every name and string value with <paramref name="map"/> of it (the newline normalization of the entry list).</summary>
    internal void MapStrings(Func<string, string> map)
    {
        for (int i = 0; i < _entries.Count; i++)
        {
            var e = _entries[i];
            _entries[i] = new(map(e.Key), e.Value.Is2 ? new Union<File, string>(map(e.Value.As2())) : e.Value);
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
