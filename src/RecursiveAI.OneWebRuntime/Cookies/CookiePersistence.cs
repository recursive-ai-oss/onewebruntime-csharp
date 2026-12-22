using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using RecursiveAI.OneWebRuntime.Host;

namespace RecursiveAI.OneWebRuntime.Cookies;

/// <summary>
/// Saves and restores a <see cref="CookieJar"/> through the host's <see cref="IStorageResolver"/>, the one seam every storage location goes through: the jar is
/// one blob in the location <c>(StorageKind.Other, "cookies")</c>. A host decides where that is (a file, a database, memory). Session cookies (no expiry) are
/// saved too, since the host chose to persist; call <see cref="CookieJar.Clear"/> on start if sessions should not survive.
/// </summary>
public static class CookiePersistence
{
    /// <summary>The storage location the jar is kept in.</summary>
    public static StorageLocation Location { get; } = new(StorageKind.Other, "cookies");

    private const string BlobName = "cookies.json";
    private const int MaxBytes = 16 * 1024 * 1024;
    private const int MaxCookies = 20_000;

    /// <summary>Serializes the unexpired cookies of the jar to UTF-8 JSON.</summary>
    /// <param name="jar">The jar.</param>
    /// <param name="now">The current time; expired cookies are left out.</param>
    public static byte[] Export(CookieJar jar, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(jar);
        using var stream = new MemoryStream();
        using (var w = new Utf8JsonWriter(stream))
        {
            w.WriteStartObject();
            w.WriteNumber("version", 1);
            w.WriteStartArray("cookies");
            foreach (Cookie c in jar.GetAllCookies(now))
            {
                w.WriteStartObject();
                w.WriteString("name", c.Name);
                w.WriteString("value", c.Value);
                w.WriteString("domain", c.Domain);
                w.WriteBoolean("hostOnly", c.HostOnly);
                w.WriteString("path", c.Path);
                if (c.Expires is { } e)
                {
                    w.WriteNumber("expires", e.ToUnixTimeMilliseconds());
                }

                w.WriteBoolean("secure", c.Secure);
                w.WriteBoolean("httpOnly", c.HttpOnly);
                w.WriteNumber("sameSite", (int)c.SameSite);
                if (c.PartitionKey is { } p)
                {
                    w.WriteString("partition", p);
                }

                w.WriteNumber("created", c.Created.ToUnixTimeMilliseconds());
                w.WriteNumber("accessed", c.LastAccessed.ToUnixTimeMilliseconds());
                w.WriteEndObject();
            }

            w.WriteEndArray();
            w.WriteEndObject();
        }

        return stream.ToArray();
    }

    /// <summary>
    /// Adds the cookies in <paramref name="json"/> (what <see cref="Export"/> wrote) to the jar. The input is untrusted: its size and the number of cookies
    /// are bounded, and every field is checked; an entry that does not fit is skipped.
    /// </summary>
    /// <param name="jar">The jar.</param>
    /// <param name="json">UTF-8 JSON.</param>
    /// <param name="now">The current time; expired cookies are dropped.</param>
    /// <returns>The number of cookies added.</returns>
    /// <exception cref="FormatException">The input is too large or is not the format <see cref="Export"/> writes.</exception>
    public static int Import(CookieJar jar, ReadOnlySpan<byte> json, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(jar);
        if (json.Length > MaxBytes)
        {
            throw new FormatException("The cookie data is too large.");
        }

        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(json.ToArray(), new JsonDocumentOptions { MaxDepth = 8 });
        }
        catch (JsonException e)
        {
            throw new FormatException("The cookie data is not valid JSON.", e);
        }

        using (doc)
        {
            if (doc.RootElement.ValueKind != JsonValueKind.Object || !doc.RootElement.TryGetProperty("cookies", out JsonElement list) || list.ValueKind != JsonValueKind.Array)
            {
                throw new FormatException("The cookie data has no cookies list.");
            }

            int added = 0;
            int seen = 0;
            foreach (JsonElement item in list.EnumerateArray())
            {
                if (++seen > MaxCookies)
                {
                    break;
                }

                if (item.ValueKind != JsonValueKind.Object || Str(item, "name") is not { } name || Str(item, "value") is not { } value || Str(item, "domain") is not { Length: > 0 } domain
                    || Str(item, "path") is not { Length: > 0 } path || path[0] != '/')
                {
                    continue;
                }

                int sameSite = Num(item, "sameSite") is { } ss and >= 0 and <= 3 ? (int)ss : 0;
                var cookie = new Cookie(name, value, domain.ToLowerInvariant())
                {
                    HostOnly = Bool(item, "hostOnly", true),
                    Path = path,
                    Expires = Num(item, "expires") is { } ex ? FromMs(ex) : null,
                    Secure = Bool(item, "secure", false),
                    HttpOnly = Bool(item, "httpOnly", false),
                    SameSite = (CookieSameSite)sameSite,
                    PartitionKey = Str(item, "partition"),
                    Created = Num(item, "created") is { } cr ? FromMs(cr) ?? now : now,
                    LastAccessed = Num(item, "accessed") is { } ac ? FromMs(ac) ?? now : now,
                };
                if (cookie.IsWellFormed() && !cookie.IsExpiredAt(now))
                {
                    jar.Add(cookie, now);
                    added++;
                }
            }

            return added;
        }
    }

    private static string? Str(JsonElement o, string name) => o.TryGetProperty(name, out JsonElement v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static long? Num(JsonElement o, string name) => o.TryGetProperty(name, out JsonElement v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out long n) ? n : null;

    private static bool Bool(JsonElement o, string name, bool fallback) =>
        o.TryGetProperty(name, out JsonElement v) && v.ValueKind is JsonValueKind.True or JsonValueKind.False ? v.GetBoolean() : fallback;

    private static DateTimeOffset? FromMs(long ms) =>
        ms is >= -62135596800000L and <= 253402300799000L ? DateTimeOffset.FromUnixTimeMilliseconds(ms) : null;

    /// <summary>Reads the saved jar from the storage location into <paramref name="jar"/>; a location with nothing saved adds nothing.</summary>
    /// <param name="jar">The jar to fill.</param>
    /// <param name="storage">The host's storage seam.</param>
    /// <param name="now">The current time.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>The number of cookies added.</returns>
    public static async Task<int> LoadAsync(CookieJar jar, IStorageResolver storage, DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(jar);
        ArgumentNullException.ThrowIfNull(storage);
        IStorageArea area = storage.Resolve(Location);
        byte[] bytes;
        try
        {
            Stream stream = await area.OpenAsync(BlobName, StorageMode.Read, cancellationToken).ConfigureAwait(false);
            await using (stream.ConfigureAwait(false))
            {
                using var copy = new MemoryStream();
                await stream.CopyToAsync(copy, cancellationToken).ConfigureAwait(false);
                bytes = copy.ToArray();
            }
        }
        catch (FileNotFoundException)
        {
            return 0;
        }

        return Import(jar, bytes, now);
    }

    /// <summary>Writes the jar to the storage location.</summary>
    /// <param name="jar">The jar to save.</param>
    /// <param name="storage">The host's storage seam.</param>
    /// <param name="now">The current time.</param>
    /// <param name="cancellationToken">Cancels the write.</param>
    public static async Task SaveAsync(CookieJar jar, IStorageResolver storage, DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(jar);
        ArgumentNullException.ThrowIfNull(storage);
        byte[] bytes = Export(jar, now);
        IStorageArea area = storage.Resolve(Location);
        Stream stream = await area.OpenAsync(BlobName, StorageMode.Write, cancellationToken).ConfigureAwait(false);
        await using (stream.ConfigureAwait(false))
        {
            await stream.WriteAsync(bytes, cancellationToken).ConfigureAwait(false);
        }
    }
}
