using System.Threading.Tasks;
using RecursiveAI.OneWebRuntime.Dom;
using RecursiveAI.OneWebRuntime.Hosting;

namespace RecursiveAI.OneWebRuntime.Notifications;

/// <summary>
/// <c>Notification</c> (Notifications API §2). Nothing is ever shown: the permission is <c>denied</c>, as in a browser whose user blocks
/// notifications, so a page that asks first does nothing more, and one that constructs anyway gets the <c>error</c> event.
/// </summary>
public partial class Notification
{
    private string _title = "";
    private NotificationOptions _options = new();

    /// <summary><c>Notification.permission</c>: always <c>denied</c>.</summary>
    public static partial NotificationPermission Permission => NotificationPermission.Denied;

    /// <summary><c>Notification.maxActions</c>: 0, as no action can be shown.</summary>
    public static partial uint MaxActions => 0;

    /// <summary><c>Notification.requestPermission(callback)</c>: calls the callback with <c>denied</c> and resolves with it.</summary>
    public static partial Task<NotificationPermission> RequestPermission(NotificationPermissionCallback? deprecatedCallback)
    {
        deprecatedCallback?.Invoke(NotificationPermission.Denied);
        return Task.FromResult(NotificationPermission.Denied);
    }

    private partial void Construct(string title, NotificationOptions? options)
    {
        _title = title;
        _options = options ?? new NotificationOptions();
        // Notifications API §2.7, show steps: without permission the notification is not shown and error fires from a task.
        ScriptingContext.Current?.Loop.QueueTask(TaskSource.DomManipulation, () => DispatchEvent(new Event("error")));
    }

    /// <summary><c>title</c>.</summary>
    public virtual partial string Title => _title;

    /// <summary><c>dir</c>.</summary>
    public virtual partial NotificationDirection Dir => _options.Dir;

    /// <summary><c>lang</c>.</summary>
    public virtual partial string Lang => _options.Lang;

    /// <summary><c>body</c>.</summary>
    public virtual partial string Body => _options.Body;

    /// <summary><c>tag</c>.</summary>
    public virtual partial string Tag => _options.Tag;

    /// <summary><c>icon</c>.</summary>
    public virtual partial string Icon => _options.Icon ?? "";

    /// <summary><c>badge</c>.</summary>
    public virtual partial string Badge => _options.Badge ?? "";

    /// <summary><c>image</c>.</summary>
    public virtual partial string Image => _options.Image ?? "";

    /// <summary><c>silent</c>.</summary>
    public virtual partial bool? Silent => _options.Silent;

    /// <summary><c>renotify</c>.</summary>
    public virtual partial bool Renotify => _options.Renotify;

    /// <summary><c>requireInteraction</c>.</summary>
    public virtual partial bool RequireInteraction => _options.RequireInteraction;

    /// <summary><c>data</c>.</summary>
    public virtual partial object? Data => _options.Data;

    /// <summary><c>close()</c>: nothing is shown, so there is nothing to close.</summary>
    public virtual partial void Close()
    {
    }
}
