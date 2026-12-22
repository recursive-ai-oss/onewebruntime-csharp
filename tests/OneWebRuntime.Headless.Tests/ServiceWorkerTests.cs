using System.Linq;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Headless.Tests;

public class ServiceWorkerTests
{
    [Fact]
    public void Registering_a_service_worker_neither_fails_nor_completes_and_nothing_is_registered()
    {
        using HeadlessPage page = Pages.Open("""
            <!doctype html><script>
            const c = navigator.serviceWorker;
            console.log('serviceWorker' in navigator); console.log(c === navigator.serviceWorker); console.log(c.controller);
            c.oncontrollerchange = () => {}; c.addEventListener('message', () => {}); c.startMessages();
            c.register('/sw.js').then(() => console.log('registered'), e => console.log('rejected ' + e.name));
            c.register('/sw.js', { scope: '/' }); c.ready.then(() => console.log('ready'));
            c.getRegistrations().then(a => console.log('count ' + a.length));
            c.getRegistration().then(r => console.log('registration ' + !!r));
            console.log('caches' in window);
            </script>
            """);
        page.RunUntilIdle();
        Assert.Equal("true|true|null|false|count 0|registration false", string.Join("|", page.Console.Select(m => m.Text)));
    }
}
