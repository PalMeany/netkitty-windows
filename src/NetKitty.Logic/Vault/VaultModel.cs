using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using NetKitty.Core.Ffi;

namespace NetKitty.Logic.Vault;

/// The unlocked vault's items, as `VaultModel` on the Mac. Owner: vault.
/// STUB from the scaffold: the vault agent replaces this with the real model and keeps
/// `Core`, `Reload()` and `Hosts` (the shell already uses them).
public sealed partial class VaultModel : ObservableObject
{
    public NetKittyCore? Core { get; set; }
    public ObservableCollection<HostRecord> Hosts { get; } = new();

    public void Reload()
    {
        if (Core is null) return;
        Hosts.Clear();
        foreach (var host in Core.ListHosts()) Hosts.Add(host);
    }
}
