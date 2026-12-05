using OneApp;
using OnePlatform;
using RecursiveAI.OneWebRuntime.AotSmokeOneApp;
#if WITH_ADAPTER
using RecursiveAI.OneWebRuntime.OneApp;
#endif

#if WITH_ADAPTER
var web = new OneAppWebRuntime(new OneAppWebRuntimeOptions());
#endif
var window = new Status();
var options = new AppOptions(window)
{
    Backend = PlatformBackendKind.Headless,
    UseGpu = false,
};
#if WITH_ADAPTER
using AppHost host = options.CreateHost(web);
#else
using AppHost host = AppHost.Create(options);
#endif
host.Step(0);
window.Text = "stepped";
host.Step(0);
Console.WriteLine(host.TextOf("t"));
#if WITH_ADAPTER
Console.WriteLine("script environment: " + web.HasScript);
#endif
return host.TextOf("t") == "stepped" ? 0 : 1;
