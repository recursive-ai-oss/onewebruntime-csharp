using System;
using System.Threading;
using System.Threading.Tasks;
using RecursiveAI.OneEcma;
using RecursiveAI.OneWebRuntime.Hosting;

namespace RecursiveAI.OneWebRuntime.Permissions;

/// <summary><c>navigator.permissions</c> (Permissions §6): the state of a permission, as the host's <see cref="Host.IPermissionPrompt"/> reports it without prompting.</summary>
public partial class Permissions
{
    private readonly ScriptingContext? _context;

    internal Permissions(ScriptingContext context)
        : this()
    {
        _context = context;
    }

    /// <summary><c>query(permissionDesc)</c>: from script the descriptor is an object with a <c>name</c>; C# passes the name as a string.</summary>
    /// <exception cref="ArgumentException">The descriptor has no name.</exception>
    public virtual partial async Task<PermissionStatus> Query(object permissionDesc)
    {
        ScriptingContext context = _context ?? throw new InvalidOperationException("These permissions have no document.");
        string? name = permissionDesc as string;
        if (permissionDesc is JsValue { AsObject: { } descriptor })
        {
            JsValue member = context.Realm.Js.Get(descriptor, "name");
            name = member.IsUndefined ? null : member.ToString();
        }
        if (string.IsNullOrEmpty(name))
        {
            throw WebErrors.TypeError("Failed to execute 'query' on 'Permissions': the descriptor has no name.");
        }
        Host.PermissionState state = await context.Host.Permissions.QueryAsync(name, context.OriginString, CancellationToken.None);
        return PermissionStatus.Make(name, state switch
        {
            Host.PermissionState.Granted => PermissionState.Granted,
            Host.PermissionState.Prompt => PermissionState.Prompt,
            _ => PermissionState.Denied,
        });
    }
}

public partial class PermissionStatus
{
    private string _name = "";
    private PermissionState _state;

    internal static PermissionStatus Make(string name, PermissionState state) => new() { _name = name, _state = state };

    /// <summary><c>state</c> when the query was made.</summary>
    public virtual partial PermissionState State => _state;

    /// <summary><c>name</c>: the permission asked about.</summary>
    public virtual partial string Name => _name;
}
