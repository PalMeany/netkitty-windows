using NetKitty.Core.Ffi;
using NetKitty.Logic.Shell;

namespace NetKitty.Logic.App;

/// The shell's own additions: the palette's sources and opening hosts in tabs.
public sealed partial class AppModel
{
    /// Where the palette's rows come from. Other areas add theirs.
    public PaletteSources Palette { get; } = new();

    /// Asks the window to open the palette. With `pickHost`, the palette only lists hosts and
    /// hands the pick back (Split with host…) instead of opening a tab.
    public event Action<PaletteMode, Action<HostRecord>?, string?>? PaletteRequested;

    public void ShowPalette(PaletteMode mode, Action<HostRecord>? pickHost = null, string? prompt = null) =>
        PaletteRequested?.Invoke(mode, pickHost, prompt);

    /// Opens a host in a new tab, through the terminal area's opener when it has set one, and
    /// puts it first in Recent connections.
    public void OpenHost(HostRecord host)
    {
        if (Palette.OpenHost is { } open) open(host);
        else Tabs.Add(new TabItem { Kind = TabKind.Terminal, Content = Pool.Open(host) });
        if (host.Id is { Length: > 0 } id) Recent.Record(id);
    }
}
