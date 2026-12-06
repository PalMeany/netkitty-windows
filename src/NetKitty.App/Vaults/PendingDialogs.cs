using NetKitty.Core.Ffi;

namespace NetKitty.App.Vaults;

// Dialogs that later commits fill in.
static class SerialDialog
{
    public static void Show(VaultContext c, string? groupId, SerialHostRecord? existing) =>
        _ = Dialogs.Inform(c.Root, "Serial", "Not available yet.");
}

