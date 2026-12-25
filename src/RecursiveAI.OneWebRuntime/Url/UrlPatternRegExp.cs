using RecursiveAI.OneEcma;

namespace RecursiveAI.OneWebRuntime.Hosting;

public partial class ScriptingContext
{
    private JsValue _regExpConstructor;
    private JsValue _regExpExec;

    // The realm's RegExp and its exec, as they were at the first URLPattern, for every later one.
    internal JsValue RegExpConstructor
    {
        get
        {
            if (_regExpConstructor.IsUndefined)
            {
                JsRealm js = Realm.Js;
                _regExpConstructor = js.Get(js.Global, "RegExp");
                _regExpExec = js.Get(js.Get(_regExpConstructor.AsObject!, "prototype").AsObject!, "exec");
            }

            return _regExpConstructor;
        }
    }

    internal JsValue RegExpExec
    {
        get
        {
            _ = RegExpConstructor;
            return _regExpExec;
        }
    }
}
