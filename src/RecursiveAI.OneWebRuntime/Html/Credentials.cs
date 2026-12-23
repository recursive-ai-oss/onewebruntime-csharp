// Credential management and Web Authentication with no authenticator and no stored credential: pages see the API a browser has, and a
// request for a credential is refused the way a user's dismissal refuses it.
using System.Threading.Tasks;

namespace RecursiveAI.OneWebRuntime.CredentialManagement
{
    public partial class CredentialsContainer
    {
        private readonly Hosting.ScriptingContext? _context;

        internal CredentialsContainer(Hosting.ScriptingContext? context)
            : this() => _context = context;

        /// <summary><c>get(options)</c>: null for a password or federated credential, of which there are none; rejects with
        /// <c>NotAllowedError</c> for a public key credential.</summary>
        public virtual partial Task<Credential?> Get(CredentialRequestOptions? options) =>
            options?.PublicKey is null ? Task.FromResult<Credential?>(null) : Task.FromException<Credential?>(Refused());

        /// <summary><c>store(credential)</c>: keeps nothing.</summary>
        public virtual partial Task Store(Credential credential) => Task.CompletedTask;

        /// <summary><c>create(options)</c>: rejects with <c>NotAllowedError</c>.</summary>
        public virtual partial Task<Credential?> Create(CredentialCreationOptions? options) => Task.FromException<Credential?>(Refused());

        /// <summary><c>preventSilentAccess()</c>.</summary>
        public virtual partial Task PreventSilentAccess() => Task.CompletedTask;

        private static System.Exception Refused() => WebErrors.Dom("The operation was not allowed.", "NotAllowedError");
    }

    public partial class Credential
    {
        /// <summary><c>Credential.isConditionalMediationAvailable()</c>: false, no credential type of this kind supports it.</summary>
        public static partial Task<bool> IsConditionalMediationAvailable() => Task.FromResult(false);
    }
}

namespace RecursiveAI.OneWebRuntime.Webauthn
{
    public partial class PublicKeyCredential
    {
        /// <summary><c>isUserVerifyingPlatformAuthenticatorAvailable()</c>: false, there is no authenticator.</summary>
        public static partial Task<bool> IsUserVerifyingPlatformAuthenticatorAvailable() => Task.FromResult(false);

        /// <summary><c>isConditionalMediationAvailable()</c>: true, as in a browser: a request can wait on a form field.</summary>
        public static new Task<bool> IsConditionalMediationAvailable() => Task.FromResult(true);
    }
}
