#nullable enable
#pragma warning disable CS0067
using System;

// The generated web API belongs to another part of the library. These stubs carry just the members the proxies
// in this project name or hide, so the generator's `new` modifiers are checked against a real base type.
namespace RecursiveAI.OneWebRuntime.Html
{
    public class FocusOptions { }
    public class ValidityState { }
    public class HTMLFormElement : HTMLElement { }
    public class HTMLButtonElement : HTMLElement { }
    public class HTMLLinkElement : HTMLElement { }

    public class HTMLElement
    {
        public string Title { get; set; } = "";
        public string Dir { get; set; } = "";
        public string Lang { get; set; } = "";
        public void Click() { }
        public void Focus(FocusOptions? options = null) { }
        public void Blur() { }
        public event EventHandler<Dom.Event>? Invalid;
    }
}

namespace RecursiveAI.OneWebRuntime.Dom
{
    public class Event { }
    public class CustomEvent : Event { }
}
