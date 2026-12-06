using CommunityToolkit.Mvvm.ComponentModel;
using NetKitty.Core.Ffi;

namespace NetKitty.Logic.Terminal;

/// One terminal tab's state. Owner: terminal. STUB from the scaffold; keep `Title`.
public sealed partial class TerminalTabModel : ObservableObject
{
    public HostRecord Host { get; }
    [ObservableProperty] private string title;

    public TerminalTabModel(HostRecord host)
    {
        Host = host;
        title = host.Label;
    }
}
