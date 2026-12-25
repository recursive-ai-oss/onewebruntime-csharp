using System;

namespace RecursiveAI.OneWebRuntime.Navigation;

/// <summary>The sandboxing flags a frame's document has (HTML §7.1.5): each one set is something the document may not do.</summary>
[Flags]
internal enum SandboxFlags
{
    None = 0,
    Navigation = 1,
    Origin = 2,
    Scripts = 4,
    Forms = 8,
    Modals = 16,
    Popups = 32,
    PopupsEscape = 64,
    TopNavigation = 128,
    TopNavigationByUser = 256,
    Downloads = 512,
    PointerLock = 1024,
    StorageAccess = 2048,
}

internal static class Sandboxing
{
    /// <summary>"Parse a sandboxing directive": everything is forbidden that no token allows; no attribute forbids nothing.</summary>
    internal static SandboxFlags Parse(string? value)
    {
        if (value is null)
        {
            return SandboxFlags.None;
        }

        SandboxFlags flags = SandboxFlags.Navigation | SandboxFlags.Origin | SandboxFlags.Scripts | SandboxFlags.Forms | SandboxFlags.Modals
            | SandboxFlags.Popups | SandboxFlags.PopupsEscape | SandboxFlags.TopNavigation | SandboxFlags.TopNavigationByUser | SandboxFlags.Downloads
            | SandboxFlags.PointerLock | SandboxFlags.StorageAccess;
        foreach (string token in value.Split(['\t', '\n', '\f', '\r', ' '], StringSplitOptions.RemoveEmptyEntries))
        {
            flags &= ~(token.ToLowerInvariant() switch
            {
                "allow-same-origin" => SandboxFlags.Origin,
                "allow-scripts" => SandboxFlags.Scripts,
                "allow-forms" => SandboxFlags.Forms,
                "allow-modals" => SandboxFlags.Modals,
                "allow-popups" => SandboxFlags.Popups,
                "allow-popups-to-escape-sandbox" => SandboxFlags.PopupsEscape,
                "allow-top-navigation" => SandboxFlags.TopNavigation | SandboxFlags.TopNavigationByUser,
                "allow-top-navigation-by-user-activation" => SandboxFlags.TopNavigationByUser,
                "allow-downloads" => SandboxFlags.Downloads,
                "allow-pointer-lock" => SandboxFlags.PointerLock,
                "allow-storage-access-by-user-activation" => SandboxFlags.StorageAccess,
                _ => SandboxFlags.None,
            });
        }

        return flags;
    }
}
