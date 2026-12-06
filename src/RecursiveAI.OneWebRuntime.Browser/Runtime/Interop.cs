using System;
using System.Runtime.InteropServices.JavaScript;
using System.Threading.Tasks;

namespace RecursiveAI.OneWebRuntime;

/// <summary>
/// The whole boundary to the page: a few generic calls into the bridge module (<c>owr-bridge.js</c>), each taking the page object, a member
/// name and the arguments. Every web API member in this package is one of these calls, so the number of imports does not grow with the API.
/// </summary>
/// <remarks>Calls run on the browser's one thread. The module is imported by <see cref="BrowserWeb.InitializeAsync()"/> before any of them is made.</remarks>
internal static partial class Interop
{
    private const string Module = "owr";

    [JSImport("setDispatcher", Module)]
    internal static partial void SetDispatcher([JSMarshalAs<JSType.Function<JSType.Number, JSType.Object, JSType.Any>>] Func<int, JSObject, object?> dispatch);

    [JSImport("setKnown", Module)]
    internal static partial void SetKnown([JSMarshalAs<JSType.Array<JSType.String>>] string[] names);

    [JSImport("idOf", Module)]
    internal static partial int IdOf(JSObject target);

    [JSImport("typeName", Module)]
    [return: JSMarshalAs<JSType.String>]
    internal static partial string? TypeName(JSObject target);

    [JSImport("tagName", Module)]
    [return: JSMarshalAs<JSType.String>]
    internal static partial string? CustomTag(JSObject target);

    [JSImport("global", Module)]
    internal static partial JSObject Global(string name);

    [JSImport("newObject", Module)]
    internal static partial JSObject NewObject();

    [JSImport("construct", Module)]
    internal static partial JSObject Construct(string name, [JSMarshalAs<JSType.Array<JSType.Any>>] object?[] args);

    [JSImport("get", Module)]
    [return: JSMarshalAs<JSType.Any>]
    internal static partial object? Get(JSObject target, string name);

    [JSImport("getStrings", Module)]
    [return: JSMarshalAs<JSType.Array<JSType.String>>]
    internal static partial string[] GetStrings(JSObject target, string name);

    [JSImport("getObjects", Module)]
    [return: JSMarshalAs<JSType.Array<JSType.Object>>]
    internal static partial JSObject[] GetObjects(JSObject target, string name);

    [JSImport("set", Module)]
    internal static partial void Set(JSObject target, string name, [JSMarshalAs<JSType.Any>] object? value);

    [JSImport("invoke", Module)]
    [return: JSMarshalAs<JSType.Any>]
    internal static partial object? Invoke(JSObject target, string name, [JSMarshalAs<JSType.Array<JSType.Any>>] object?[] args);

    [JSImport("invokeVoid", Module)]
    internal static partial void InvokeVoid(JSObject target, string name, [JSMarshalAs<JSType.Array<JSType.Any>>] object?[] args);

    [JSImport("invokeStrings", Module)]
    [return: JSMarshalAs<JSType.Array<JSType.String>>]
    internal static partial string[] InvokeStrings(JSObject target, string name, [JSMarshalAs<JSType.Array<JSType.Any>>] object?[] args);

    [JSImport("invokeObjects", Module)]
    [return: JSMarshalAs<JSType.Array<JSType.Object>>]
    internal static partial JSObject[] InvokeObjects(JSObject target, string name, [JSMarshalAs<JSType.Array<JSType.Any>>] object?[] args);

    [JSImport("invokeAsync", Module)]
    [return: JSMarshalAs<JSType.Promise<JSType.Any>>]
    internal static partial Task<object?> InvokeAsync(JSObject target, string name, [JSMarshalAs<JSType.Array<JSType.Any>>] object?[] args);

    [JSImport("invokeVoidAsync", Module)]
    internal static partial Task InvokeVoidAsync(JSObject target, string name, [JSMarshalAs<JSType.Array<JSType.Any>>] object?[] args);

    [JSImport("call", Module)]
    [return: JSMarshalAs<JSType.Any>]
    internal static partial object? Call(JSObject function, [JSMarshalAs<JSType.Array<JSType.Any>>] object?[] args);

    [JSImport("makeFunction", Module)]
    internal static partial JSObject MakeFunction(int id);

    [JSImport("importModule", Module)]
    [return: JSMarshalAs<JSType.Promise<JSType.Object>>]
    internal static partial Task<JSObject> ImportModule(string specifier);

    [JSImport("addImportMap", Module)]
    internal static partial void AddImportMap(string json);

    [JSImport("addScript", Module)]
    internal static partial Task AddScript(string source, bool isModule, bool isUrl);

    [JSImport("iterateStrings", Module)]
    [return: JSMarshalAs<JSType.Array<JSType.String>>]
    internal static partial string[] IterateStrings(JSObject target);

    [JSImport("iterateObjects", Module)]
    [return: JSMarshalAs<JSType.Array<JSType.Object>>]
    internal static partial JSObject[] IterateObjects(JSObject target);

    [JSImport("iteratePairs", Module)]
    [return: JSMarshalAs<JSType.Array<JSType.String>>]
    internal static partial string[] IteratePairs(JSObject target);

    [JSImport("unbox", Module)]
    internal static partial JSObject Unbox(JSObject target);

    [JSImport("iterateEntries", Module)]
    [return: JSMarshalAs<JSType.Array<JSType.Any>>]
    internal static partial object?[] IterateEntries(JSObject target);

    [JSImport("bytesOf", Module)]
    [return: JSMarshalAs<JSType.Array<JSType.Number>>]
    internal static partial byte[] BytesOf(JSObject view);

    [JSImport("evaluate", Module)]
    internal static partial string Evaluate(string source);

    [JSImport("whenSettled", Module)]
    internal static partial Task WhenSettled();

    [JSImport("arrayOf", Module)]
    internal static partial JSObject ArrayOf([JSMarshalAs<JSType.Array<JSType.Any>>] object?[] items);

    [JSImport("constructWith", Module)]
    internal static partial JSObject ConstructWith(JSObject constructor, [JSMarshalAs<JSType.Array<JSType.Any>>] object?[] args);

    [JSImport("isArray", Module)]
    internal static partial bool IsArray(JSObject value);

    [JSImport("toAnyArray", Module)]
    [return: JSMarshalAs<JSType.Array<JSType.Any>>]
    internal static partial object?[] ToAnyArray(JSObject value);

    [JSImport("keys", Module)]
    [return: JSMarshalAs<JSType.Array<JSType.String>>]
    internal static partial string[] Keys(JSObject value);

    [JSImport("callAsync", Module)]
    [return: JSMarshalAs<JSType.Promise<JSType.Any>>]
    internal static partial Task<object?> CallAsync(JSObject function, [JSMarshalAs<JSType.Array<JSType.Any>>] object?[] args);

    [JSImport("asTask", Module)]
    [return: JSMarshalAs<JSType.Promise<JSType.Any>>]
    internal static partial Task<object?> AsTask(JSObject promise);
}
