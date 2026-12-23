using System.Linq;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Headless.Tests;

public class NotificationTests
{
    [Fact]
    public void Notifications_are_denied_and_constructing_one_fires_error()
    {
        using HeadlessPage page = Pages.Open("""
            <!doctype html><script>
            console.log(Notification.permission);
            Notification.requestPermission(p => console.log('callback ' + p)).then(p => console.log('resolved ' + p));
            const n = new Notification('t', { body: 'b' }); n.onerror = () => console.log('error ' + n.title + n.body);
            </script>
            """);
        page.RunUntilIdle();
        Assert.Equal("denied|callback denied|resolved denied|error tb", string.Join("|", page.Console.Select(m => m.Text)));
    }
}
