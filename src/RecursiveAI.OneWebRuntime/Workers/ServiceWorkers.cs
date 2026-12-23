using System.Collections.Generic;
using System.Threading.Tasks;
using RecursiveAI.OneWebRuntime.Workers;

namespace RecursiveAI.OneWebRuntime.Workers
{
    public partial class ServiceWorkerContainer
    {
        // No service worker is ever run, so a registration never completes and the page is never ready for one. The promises stay pending:
        // a rejection would be a new error on a page that registers without a catch, and a registration object would claim a worker that
        // does not exist. Pages that feature-detect service workers then behave as on a first visit whose worker is still being fetched.
        private Task<ServiceWorkerRegistration>? _pending;

        private Task<ServiceWorkerRegistration> Pending => _pending ??= new TaskCompletionSource<ServiceWorkerRegistration>().Task;

        internal ServiceWorkerContainer(bool _)
            : this()
        {
        }

        /// <summary><c>controller</c> (Service Workers §3.4.1): null, as no worker controls the page.</summary>
        public virtual partial ServiceWorker? Controller => null;

        /// <summary><c>ready</c> (§3.4.2): never completes, as no worker becomes active.</summary>
        public virtual partial Task<ServiceWorkerRegistration> Ready => Pending;

        /// <summary><c>register(scriptURL, options)</c> (§3.4.3): never completes, and the script is not fetched.</summary>
        public virtual partial Task<ServiceWorkerRegistration> Register(string scriptURL, RegistrationOptions? options) => Pending;

        /// <summary><c>getRegistration(clientURL)</c> (§3.4.4): no registration.</summary>
        public virtual partial Task<ServiceWorkerRegistration?> GetRegistration(string clientURL) => Task.FromResult<ServiceWorkerRegistration?>(null);

        /// <summary><c>getRegistrations()</c> (§3.4.5): empty.</summary>
        public virtual partial Task<IReadOnlyList<ServiceWorkerRegistration>> GetRegistrations() => Task.FromResult<IReadOnlyList<ServiceWorkerRegistration>>([]);

        /// <summary><c>startMessages()</c> (§3.4.6): nothing is queued, as no worker sends messages.</summary>
        public virtual partial void StartMessages()
        {
        }
    }
}

namespace RecursiveAI.OneWebRuntime.Html
{
    public partial class Navigator
    {
        private ServiceWorkerContainer? _serviceWorker;

        /// <summary><c>serviceWorker</c> (Service Workers §3.4). Service workers do not run: see <see cref="ServiceWorkerContainer"/>.</summary>
        public virtual partial ServiceWorkerContainer ServiceWorker => _serviceWorker ??= new ServiceWorkerContainer(true);
    }
}
