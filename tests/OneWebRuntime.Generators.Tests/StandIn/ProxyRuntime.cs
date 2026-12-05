// Stand-in code: the analyzer rules below describe a public library API, which this file is not.
#pragma warning disable CA1822, CA1716, CA1720, CA1000, CA1040, CA1062
#nullable enable
using System;
using System.Threading.Tasks;

// The surface the generated proxies call into. The real implementations belong to the runtime package; these
// stand-ins let the generator's output be compiled and its member surface asserted before that exists.
namespace RecursiveAI.OneWebRuntime.Proxies
{
    public readonly struct JsHandle { }

    public readonly struct JsRest
    {
        public JsRest(object? value) { Value = value; }
        public object? Value { get; }
    }

    public abstract class JsProxy
    {
        protected JsProxy(JsHandle handle) { JsHandle = handle; }
        public JsHandle JsHandle { get; }
    }

    public abstract class JsRecord
    {
        protected T Get<T>(string name) => default!;
        protected void Set<T>(string name, T value) { }
    }

    public interface IJsProxyFactory<TSelf>
    {
        static abstract TSelf Wrap(JsHandle handle);
    }

    public readonly struct Union<T1, T2> { }
    public readonly struct Union<T1, T2, T3> { }
    public readonly struct Union<T1, T2, T3, T4> { }

    public class CustomEvent<TDetail> : JsProxy
    {
        public CustomEvent(JsHandle handle) : base(handle) { }
        public TDetail Detail => default!;
    }

    [AttributeUsage(AttributeTargets.Class)]
    public sealed class JsElementAttribute : Attribute
    {
        public JsElementAttribute(string tagName) { TagName = tagName; }
        public string TagName { get; }
        public string? Module { get; set; }
    }

    public static class JsBridge
    {
        public static JsRest Rest(object? list) => new JsRest(list);
        public static JsHandle Construct(string module, string export, object?[] args) => default;
        public static T Get<T>(object target, string name) => default!;
        public static void Set<T>(object target, string name, T value) { }
        public static T GetStatic<T>(string module, string cls, string name) => default!;
        public static void SetStatic<T>(string module, string cls, string name, T value) { }
        public static T GetExport<T>(string module, string path) => default!;
        public static void SetExport<T>(string module, string path, T value) { }
        public static T GetItem<T>(object target, object key) => default!;
        public static void SetItem<T>(object target, object key, T value) { }
        public static void Invoke(object target, string name, object?[] args) { }
        public static T Invoke<T>(object target, string name, object?[] args) => default!;
        public static Task InvokeAsync(object target, string name, object?[] args) => Task.CompletedTask;
        public static Task<T> InvokeAsync<T>(object target, string name, object?[] args) => Task.FromResult<T>(default!);
        public static void Call(object target, object?[] args) { }
        public static T Call<T>(object target, object?[] args) => default!;
        public static Task CallAsync(object target, object?[] args) => Task.CompletedTask;
        public static Task<T> CallAsync<T>(object target, object?[] args) => Task.FromResult<T>(default!);
        public static void InvokeStatic(string module, string cls, string name, object?[] args) { }
        public static T InvokeStatic<T>(string module, string cls, string name, object?[] args) => default!;
        public static Task InvokeStaticAsync(string module, string cls, string name, object?[] args) => Task.CompletedTask;
        public static Task<T> InvokeStaticAsync<T>(string module, string cls, string name, object?[] args) => Task.FromResult<T>(default!);
        public static void InvokeExport(string module, string path, object?[] args) { }
        public static T InvokeExport<T>(string module, string path, object?[] args) => default!;
        public static Task InvokeExportAsync(string module, string path, object?[] args) => Task.CompletedTask;
        public static Task<T> InvokeExportAsync<T>(string module, string path, object?[] args) => Task.FromResult<T>(default!);
        public static void AddListener<TArgs>(object target, string eventName, EventHandler<TArgs>? handler) { }
        public static void RemoveListener<TArgs>(object target, string eventName, EventHandler<TArgs>? handler) { }
    }
}

namespace RecursiveAI.OneWebRuntime.Dom
{
    public class Event { }
    public class CustomEvent : Event { }
}

