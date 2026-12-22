using System.Linq;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Headless.Tests;

public sealed class CredentialTests
{
    private static string Run(string body)
    {
        using HeadlessPage page = Pages.Open("<!doctype html><body>" + body);
        page.RunUntilIdle();
        return string.Join("|", page.Console.Select(m => m.Text));
    }

    [Fact]
    public void Web_authentication_is_present_with_no_authenticator()
    {
        string log = Run("""
            <script>
            (async () => {
              const present = !!(navigator.credentials && navigator.credentials.create && navigator.credentials.get && window.PublicKeyCredential);
              const platform = await PublicKeyCredential.isUserVerifyingPlatformAuthenticatorAvailable();
              const conditional = await PublicKeyCredential.isConditionalMediationAvailable();
              const refused = await navigator.credentials.get({publicKey: {challenge: new Uint8Array(8)}}).then(() => 'no', e => e.name);
              console.log([present, platform, conditional, await navigator.credentials.get({password: true}), refused].join());
            })();
            </script>
            """);
        Assert.Equal("true,false,true,,NotAllowedError", log);
    }
}
