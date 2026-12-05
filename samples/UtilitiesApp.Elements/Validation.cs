using RecursiveAI.OneWebRuntime.Proxies;

namespace UtilitiesApp.Js;

/// <summary>
/// Typed results for Zod schemas. The proxies generated from Zod's declarations build and chain schemas; what a schema returns is computed by Zod's type
/// machinery (<c>output&lt;this&gt;</c>), which a C# class cannot state, so these helpers take the output type from the caller and type what Zod reports.
/// </summary>
public static class ZodSchemas
{
    /// <summary>Parses <paramref name="value"/> with the schema and returns the result as <typeparamref name="T"/>; throws when Zod rejects it.</summary>
    /// <typeparam name="T">The schema's output type as C# reads it: <see cref="string"/>, <see cref="double"/>, <see cref="bool"/>, a record, a list.</typeparam>
    /// <param name="schema">Any Zod schema proxy.</param>
    /// <param name="value">A C# or script value: primitives, dictionaries, lists, <see cref="DateTimeOffset"/>.</param>
    /// <exception cref="RecursiveAI.OneEcma.JsException">Zod threw a <c>ZodError</c>; use <see cref="SafeParse{T}"/> to read its issues.</exception>
    public static T Parse<T>(this JsProxy schema, object? value) => JsBridge.Invoke<T>(schema, "parse", [value]);

    /// <summary>Parses <paramref name="value"/> with the schema and reports success or the typed issues (<c>safeParse</c>).</summary>
    /// <typeparam name="T">The schema's output type as C# reads it.</typeparam>
    /// <param name="schema">Any Zod schema proxy.</param>
    /// <param name="value">A C# or script value.</param>
    public static ZodResult<T> SafeParse<T>(this JsProxy schema, object? value)
    {
        JsConversions.Class<ZodResult<T>>();
        return JsBridge.Invoke<ZodResult<T>>(schema, "safeParse", [value]);
    }

    /// <summary>
    /// <see cref="SafeParse{T}"/> for a schema whose output is an object the proxy generator wrote a record for (a TypeScript interface such as the sample's
    /// <c>Booking</c>): the record is registered first so <see cref="ZodResult{T}.Data"/> comes back typed.
    /// </summary>
    /// <typeparam name="T">The generated record type.</typeparam>
    /// <param name="schema">Any Zod schema proxy.</param>
    /// <param name="value">A C# or script value.</param>
    public static ZodResult<T> SafeParseRecord<T>(this JsProxy schema, object? value)
        where T : class, IJsRegistered<T>
    {
        JsConversions.Class<T>();
        return SafeParse<T>(schema, value);
    }
}

/// <summary>What <c>safeParse</c> returns: <see cref="Success"/> with <see cref="Data"/>, or <see cref="Error"/> with its issues.</summary>
/// <typeparam name="T">The schema's output type.</typeparam>
public sealed class ZodResult<T> : JsRecord, IJsRegistered<ZodResult<T>>
{
    static void IJsRegistered<ZodResult<T>>.RegisterSelf()
    {
        JsConversions.Class<ZodError>();
        JsRecordFactory.Register<ZodResult<T>>(static () => new ZodResult<T>());
    }

    /// <summary>True when the value passed.</summary>
    [JsName("success")]
    public bool Success => Get<bool>("success");

    /// <summary>The parsed value; meaningful when <see cref="Success"/>.</summary>
    [JsName("data")]
    public T? Data => Get<T?>("data");

    /// <summary>The failure; null when <see cref="Success"/>.</summary>
    [JsName("error")]
    public ZodError? Error => Get<ZodError?>("error");
}

/// <summary>Zod's <c>ZodError</c>: the list of what was wrong.</summary>
public sealed class ZodError : JsRecord, IJsRegistered<ZodError>
{
    static void IJsRegistered<ZodError>.RegisterSelf()
    {
        JsConversions.Class<ZodIssue>();
        JsConversions.List<ZodIssue>();
        JsRecordFactory.Register<ZodError>(static () => new ZodError());
    }

    /// <summary>Every issue, in the order Zod found them.</summary>
    [JsName("issues")]
    public IReadOnlyList<ZodIssue> Issues => Get<IReadOnlyList<ZodIssue>>("issues");
}

/// <summary>One thing wrong with the value (<c>$ZodIssue</c>).</summary>
public sealed class ZodIssue : JsRecord, IJsRegistered<ZodIssue>
{
    static void IJsRegistered<ZodIssue>.RegisterSelf()
    {
        JsConversions.List<object>();
        JsRecordFactory.Register<ZodIssue>(static () => new ZodIssue());
    }

    /// <summary>Zod's issue code: <c>invalid_type</c>, <c>too_small</c>, <c>custom</c>, …</summary>
    [JsName("code")]
    public string Code => Get<string>("code");

    /// <summary>The message, as the schema words it.</summary>
    [JsName("message")]
    public string Message => Get<string>("message");

    /// <summary>Where in the value: property names (<see cref="string"/>) and list indexes (<see cref="double"/>), outermost first.</summary>
    [JsName("path")]
    public IReadOnlyList<object> Path => Get<IReadOnlyList<object>>("path");

    /// <summary>The path as one text, the segments joined with dots (<c>tags.1</c>); empty for the value itself.</summary>
    public string PathText => string.Join('.', Path.Select(static p => Convert.ToString(p, System.Globalization.CultureInfo.InvariantCulture)));
}
