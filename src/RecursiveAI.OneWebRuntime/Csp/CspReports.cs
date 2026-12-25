using System;
using System.Buffers;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using RecursiveAI.OneWebRuntime.Fetch;
using RecursiveAI.OneWebRuntime.Host;

namespace RecursiveAI.OneWebRuntime.Csp;

/// <summary>What a violation report says about the document or worker it happened in.</summary>
internal sealed record CspReportSource(Uri Document, string Origin, string Referrer, int Status, IReadOnlyDictionary<string, Uri>? Endpoints);

/// <summary>Sends violation reports: <c>report-uri</c> (CSP3 §5.5) and <c>report-to</c> with <c>Reporting-Endpoints</c> (Reporting API).</summary>
internal static class CspReports
{
    private static readonly char[] Spaces = [' ', '\t', '\n', '\r', '\f'];

    /// <summary>A URL as reports give it: without fragment and user name, and only the scheme where it is not one of the network's.</summary>
    internal static string Strip(Uri url) => url.Scheme is "http" or "https" or "ws" or "wss"
        ? url.GetComponents(UriComponents.SchemeAndServer | UriComponents.PathAndQuery, UriFormat.UriEscaped)
        : url.Scheme;

    /// <summary>The endpoints a <c>Reporting-Endpoints</c> header names; only trustworthy addresses count.</summary>
    internal static IReadOnlyDictionary<string, Uri>? Endpoints(IEnumerable<KeyValuePair<string, string>> headers, Uri document)
    {
        Dictionary<string, Uri>? endpoints = null;
        foreach (KeyValuePair<string, string> header in headers)
        {
            if (!header.Key.Equals("Reporting-Endpoints", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            // A structured-field dictionary of strings: name="url", name="url".
            string value = header.Value;
            for (int at = 0; at < value.Length;)
            {
                int equals = value.IndexOf('=', at);
                int open = equals < 0 ? -1 : equals + 1;
                if (open < 0 || open >= value.Length || value[open] != '"')
                {
                    break;
                }

                int close = value.IndexOf('"', open + 1);
                if (close < 0)
                {
                    break;
                }

                if (Uri.TryCreate(document, value[(open + 1)..close], out Uri? url) && url.Scheme is "http" or "https" && Referrers.IsTrustworthy(url))
                {
                    (endpoints ??= new(StringComparer.Ordinal))[value[at..equals].Trim()] = url;
                }

                int comma = value.IndexOf(',', close);
                at = comma < 0 ? value.Length : comma + 1;
            }
        }

        return endpoints;
    }

    /// <summary>
    /// Sends the reports the violated policy asks for, without anyone waiting for them. <paramref name="resolver"/> is one that no
    /// policy of the document applies to.
    /// </summary>
    internal static void Send(IResourceResolver resolver, CspViolation violation, CspReportSource source, bool secure, bool upgrade)
    {
        CspPolicy policy = violation.Policy;
        if (policy.Directive("report-to") is [var group, ..])
        {
            if (source.Endpoints?.GetValueOrDefault(group) is { } endpoint)
            {
                _ = PostAsync(resolver, endpoint, Json(violation, source, reportingApi: true), "application/reports+json", source, secure, upgrade, cors: true);
            }
        }
        else if (policy.Directive("report-uri") is { } targets)
        {
            byte[] body = Json(violation, source, reportingApi: false);
            foreach (string target in targets.AsSpan(0, Math.Min(targets.Length, 8)))
            {
                if (Uri.TryCreate(policy.Self, target, out Uri? url) && url.Scheme is "http" or "https")
                {
                    _ = PostAsync(resolver, url, body, "application/csp-report", source, secure, upgrade, cors: false);
                }
            }
        }
    }

    private static byte[] Json(CspViolation violation, CspReportSource source, bool reportingApi)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var json = new Utf8JsonWriter(buffer))
        {
            string disposition = violation.Policy.ReportOnly ? "report" : "enforce";
            if (reportingApi)
            {
                json.WriteStartArray();
                json.WriteStartObject();
                json.WriteNumber("age", 0);
                json.WriteString("type", "csp-violation");
                json.WriteString("url", Strip(source.Document));
                json.WriteStartObject("body");
                json.WriteString("documentURL", Strip(source.Document));
                json.WriteString("referrer", source.Referrer);
                json.WriteString("blockedURL", violation.Blocked);
                json.WriteString("effectiveDirective", violation.EffectiveDirective);
                json.WriteString("originalPolicy", violation.Policy.Text);
                json.WriteString("sample", violation.Sample);
                json.WriteString("disposition", disposition);
                json.WriteNumber("statusCode", source.Status);
                json.WriteEndObject();
                json.WriteEndObject();
                json.WriteEndArray();
            }
            else
            {
                json.WriteStartObject();
                json.WriteStartObject("csp-report");
                json.WriteString("document-uri", Strip(source.Document));
                json.WriteString("referrer", source.Referrer);
                json.WriteString("violated-directive", violation.EffectiveDirective);
                json.WriteString("effective-directive", violation.EffectiveDirective);
                json.WriteString("original-policy", violation.Policy.Text);
                json.WriteString("disposition", disposition);
                json.WriteString("blocked-uri", violation.Blocked);
                json.WriteNumber("status-code", source.Status);
                json.WriteString("script-sample", violation.Sample);
                json.WriteEndObject();
                json.WriteEndObject();
            }
        }

        return buffer.WrittenSpan.ToArray();
    }

    private static async Task PostAsync(
        IResourceResolver resolver, Uri url, byte[] body, string type, CspReportSource source, bool secure, bool upgrade, bool cors)
    {
        if (upgrade)
        {
            url = PolicyResolver.UpgradeInsecure(url);
        }

        if (secure && !Referrers.IsTrustworthy(url))
        {
            return;
        }

        bool sameOrigin = Cors.OriginOf(url) == source.Origin;
        string? initiator = source.Origin == "null" ? null : source.Origin;
        ResourceRequest Request(string method, List<KeyValuePair<string, string>> headers, byte[]? content = null) => new(url, ResourceKind.Other)
        {
            Destination = "report",
            // A report is still sent when the page that caused it is left.
            Keepalive = true,
            Method = method,
            Body = content,
            Headers = headers,
            Mode = cors ? "cors" : "no-cors",
            Credentials = sameOrigin ? "include" : "omit",
            Redirect = "manual",
            InitiatorOrigin = initiator,
        };

        try
        {
            // A content type a form could not send needs the other origin's permission first.
            if (cors && !sameOrigin)
            {
                using ResourceResponse preflight = await resolver.FetchAsync(
                    Request("OPTIONS", [new("Origin", source.Origin), new("Access-Control-Request-Method", "POST"), new("Access-Control-Request-Headers", "content-type")]),
                    CancellationToken.None).ConfigureAwait(false);
                if (preflight.Status is < 200 or > 299 || Cors.Check(preflight.Headers, source.Origin, withCredentials: false) is not null
                    || Cors.Header(preflight.Headers, "Access-Control-Allow-Headers") is not { } allowed
                    || !(allowed.Trim() == "*" || allowed.Contains("content-type", StringComparison.OrdinalIgnoreCase)))
                {
                    return;
                }
            }

            ResourceRequest post = Request("POST", [new("Content-Type", type), new("Origin", source.Origin)], body);
            using ResourceResponse response = await resolver.FetchAsync(post, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception e) when (e is ResourceResolverException or IOException or HttpRequestException or OperationCanceledException or ObjectDisposedException)
        {
            // A report that cannot be delivered is dropped.
        }
    }
}
