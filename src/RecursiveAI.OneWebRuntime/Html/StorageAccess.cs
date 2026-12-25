using System.Threading.Tasks;
using RecursiveAI.OneWebRuntime.Cookies;
using RecursiveAI.OneWebRuntime.Hosting;
using RecursiveAI.OneWebRuntime.Navigation;

namespace RecursiveAI.OneWebRuntime.Dom;

// The Storage Access API as a browser that asks nobody. It answers what the cookie jar does: a document has access when the jar gives it the
// unpartitioned cookies of its site anyway, and a request for more is refused. Nothing is ever granted beyond that, so the jar needs no grants.
// A frame of the page's own site inside a frame of another site is third-party to the jar, and so is refused here too.
public partial class Document
{
    /// <summary>
    /// Implements <c>hasStorageAccess()</c>: whether this document gets its site's unpartitioned cookies, by the rule of <see cref="Host.WebHost.Cookies"/>.
    /// Event-loop thread only; settles in a later task (Storage Access API §3.1).
    /// </summary>
    /// <returns>True for a top-level or first-party document and under <see cref="ThirdPartyCookiePolicy.Allow"/>; false for a third-party
    /// document otherwise, and for one with an opaque origin or outside a secure context. Faults with <c>InvalidStateError</c> when the document
    /// is not fully active.</returns>
    public virtual partial Task<bool> HasStorageAccess()
    {
        var result = new TaskCompletionSource<bool>(ImmediatePromiseState.Instance);
        if (ActiveScripting() is not { } context)
        {
            result.SetException(new DomException("The document is not fully active.", "InvalidStateError"));
        }
        else if (context.OriginString == "null" || !IsSecure(context) || TopOrigin(context) == "null")
        {
            result.SetResult(false);
        }
        else
        {
            bool access = HasUnpartitionedCookies(context);
            context.Loop.QueueTask(TaskSource.Networking, () => result.SetResult(access));
        }

        return result.Task;
    }

    /// <summary>
    /// Implements <c>requestStorageAccess()</c> without asking anyone: it succeeds where <see cref="HasStorageAccess"/> is true and is refused
    /// elsewhere. A refusal consumes the user activation. Event-loop thread only; settles in a later task (Storage Access API §3.2).
    /// </summary>
    /// <returns>A task that faults with <c>InvalidStateError</c> when the document is not fully active, and with <c>NotAllowedError</c> when it is
    /// third-party under the cookie jar's rule, has an opaque origin, is outside a secure context, or is sandboxed without
    /// <c>allow-storage-access-by-user-activation</c>.</returns>
    public virtual partial Task RequestStorageAccess()
    {
        var result = new TaskCompletionSource(ImmediatePromiseState.Instance);
        if (ActiveScripting() is not { } context)
        {
            result.SetException(new DomException("The document is not fully active.", "InvalidStateError"));
        }
        else if (!IsSecure(context) || context.OriginString == "null" || TopOrigin(context) == "null" || (context.Sandbox & SandboxFlags.StorageAccess) != 0)
        {
            result.SetException(Refused());
        }
        else
        {
            bool access = HasUnpartitionedCookies(context);
            context.Loop.QueueTask(TaskSource.Networking, () =>
            {
                if (access)
                {
                    result.SetResult();
                    return;
                }

                // HTML "consume user activation": in every document of the window.
                if (context.Navigable is { } navigable)
                {
                    Html.Fullscreen.ConsumeActivation(navigable.Top);
                }
                else
                {
                    Ctx.Activation.TryConsume();
                }

                result.SetException(Refused());
            });
        }

        return result.Task;
    }

    private static DomException Refused() => new("The document may not access its unpartitioned cookies.", "NotAllowedError");

    // The script environment of this document while it is fully active.
    private ScriptingContext? ActiveScripting() =>
        Ctx.Scripting is { } context && ReferenceEquals(context.DocumentObject, this)
            && (context.Navigable is null || Html.Fullscreen.IsFullyActive(this))
            ? context
            : null;

    private static bool IsSecure(ScriptingContext context) =>
        context.CreationUrl.Scheme != "http" || CookieJar.IsSecureUrl(context.CreationUrl);

    private static string TopOrigin(ScriptingContext context) => context.Navigable?.Top.ActiveContext.OriginString ?? context.OriginString;

    private static bool HasUnpartitionedCookies(ScriptingContext context) =>
        context.Host.Cookies.ThirdParty == ThirdPartyCookiePolicy.Allow || context.PartitionSite is null;
}
