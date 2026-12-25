using System;
using RecursiveAI.OneWebRuntime.Host;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Headless.Tests;

/// <summary><c>navigator.userAgentData</c>: what the host gives, where it is exposed and what it answers.</summary>
public sealed class UserAgentDataTests
{
    private static readonly UserAgentMetadata Data = new()
    {
        Brands = [new("Some", "7"), new("Other", "8")],
        FullVersionList = [new("Some", "7.1.2.3")],
        FullVersion = "7.1.2.3",
        Platform = "Android",
        PlatformVersion = "14.0.0",
        Model = "A model",
        Mobile = true,
        FormFactors = ["Mobile"],
    };

    private static HeadlessPage Open(string address, string html, UserAgentMetadata? data)
    {
        var url = new Uri(address);
        var files = new MapResolver().Add(url.AbsolutePath, html);
        HeadlessPage page = HeadlessPage.Load(url, new HeadlessOptions { Resolver = files, Navigator = new NavigatorInfo { UserAgentData = data } });
        page.RunUntilIdle();
        return page;
    }

    private static string Eval(HeadlessPage page, string script)
    {
        string result = page.RunOnLoop(() => page.Script.Engine.ToDisplayString(page.Script.Engine.Evaluate(script)));
        page.RunUntilIdle();
        return result;
    }

    private const string Present = "['userAgentData' in navigator, typeof NavigatorUAData].join()";

    [Theory]
    [InlineData("https://app.test/index.html", true, "true,function")]
    [InlineData("http://localhost/index.html", true, "true,function")]
    [InlineData("http://app.test/index.html", true, "false,function")]
    [InlineData("https://app.test/index.html", false, "false,undefined")]
    public void It_is_there_in_secure_contexts_when_the_host_gives_values(string address, bool given, string expected)
    {
        using HeadlessPage page = Open(address, "", given ? Data : null);
        Assert.Equal(expected, Eval(page, Present));
    }

    [Fact]
    public void Windows_frames_and_workers_answer_the_same()
    {
        using HeadlessPage page = Open("https://app.test/index.html", """
            <script>
              window.say = v => console.log(v);
              document.documentElement.append(document.createElement("body"));
              const low = n => JSON.stringify(n.userAgentData);
              say(low(navigator));
              const f = document.body.appendChild(document.createElement('iframe'));
              say(low(f.contentWindow.navigator));
              navigator.userAgentData.getHighEntropyValues(['wow64', 'model', 'fullVersionList', 'platformVersion', 'nothing'])
                .then(v => say(Object.keys(v).join() + ' ' + JSON.stringify(v.fullVersionList) + v.model + v.wow64));
              const d = navigator.userAgentData;
              say([Object.keys(Object.getPrototypeOf(d)).join(), Object.isFrozen(d.brands), String(d)].join(';'));
              d.getHighEntropyValues().catch(e => say(e.name));
              const w = new Worker(URL.createObjectURL(new Blob(['postMessage(JSON.stringify(navigator.userAgentData))'])));
              w.onmessage = e => say('worker ' + e.data);
            </script>
            """, Data);
        page.RunUntilIdle();
        const string Low = """{"brands":[{"brand":"Some","version":"7"},{"brand":"Other","version":"8"}],"mobile":true,"platform":"Android"}""";
        var log = string.Join("\n", System.Linq.Enumerable.Select(page.Console, m => m.Text));
        Assert.Contains(Low + "\n" + Low, log, StringComparison.Ordinal);
        Assert.Contains("brands,fullVersionList,mobile,model,platform,platformVersion,wow64 [{\"brand\":\"Some\",\"version\":\"7.1.2.3\"}]A modelfalse", log, StringComparison.Ordinal);
        // Not compared: Chrome makes a new brands array at each read; here it is the same one while unchanged, as for every FrozenArray
        // attribute (Web IDL).
        Assert.Contains("brands,mobile,platform,getHighEntropyValues,toJSON;true;[object NavigatorUAData]", log, StringComparison.Ordinal);
        Assert.Contains("TypeError", log, StringComparison.Ordinal);
        Assert.Contains("worker " + Low, log, StringComparison.Ordinal);
    }
}
