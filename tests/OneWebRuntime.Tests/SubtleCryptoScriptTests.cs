using RecursiveAI.OneHtml.Mutation;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Tests;

// Algorithm and key dictionaries as script passes them: plain objects (Web Cryptography API 18.4.4).
public sealed class SubtleCryptoScriptTests
{
    [Fact]
    public void Script_objects_name_algorithms_and_keys()
    {
        var env = new Env(MutableDocument.Parse("<p></p>"));
        env.Script(
            """
            (async () => {
              const data = new Uint8Array([1, 2, 3]);
              log((await crypto.subtle.digest({ name: 'SHA-256' }, data)).byteLength);
              const hmac = { name: 'HMAC', hash: { name: 'SHA-256' } };
              const key = await crypto.subtle.importKey('jwk', { kty: 'oct', k: 'c2VjcmV0c2VjcmV0' }, hmac, false, ['sign', 'verify']);
              const signature = await crypto.subtle.sign({ name: 'HMAC' }, key, data);
              log(await crypto.subtle.verify({ name: 'HMAC' }, key, signature, data));
              const base = await crypto.subtle.importKey('raw', data, 'PBKDF2', false, ['deriveBits']);
              const bits = await crypto.subtle.deriveBits({ name: 'PBKDF2', hash: 'SHA-256', salt: data, iterations: 2 }, base, 128);
              log(bits.byteLength);
            })().catch(e => log(e.name + ': ' + e.message));
            """);
        env.Run();
        Assert.Equal(["32", "true", "16"], env.Log);
    }
}
