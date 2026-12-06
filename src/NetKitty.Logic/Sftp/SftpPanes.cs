using CommunityToolkit.Mvvm.ComponentModel;

namespace NetKitty.Logic.Sftp;

/// One of the two panes of the SFTP tab.
public enum PaneSide { Left, Right }

public static class PaneSideExtensions
{
    public static PaneSide Other(this PaneSide side) => side == PaneSide.Left ? PaneSide.Right : PaneSide.Left;
}

/// The two panes of the SFTP tab, as `SftpPanes` on the Mac. Either can be this PC, a
/// host, or the host picker (null), so files go Local to Remote, Remote to Local, between
/// two hosts, or between two folders of one host.
public sealed partial class SftpPanes : ObservableObject
{
    [ObservableProperty] private FilePaneModel? left;
    [ObservableProperty] private FilePaneModel? right;

    /// The left pane's folder on this PC. It keeps its folder while the pane shows a host.
    public FilePaneModel Local { get; }
    /// The right pane's, made the first time that pane shows this PC.
    FilePaneModel? rightLocal;
    readonly Func<FilePaneModel> makeLocal;
    readonly Func<string, FilePaneModel?> makeRemote;

    /// Called with a host pane as it closes, so its transfers stop.
    public event Action<FilePaneModel>? Closing;

    public SftpPanes(FilePaneModel local, Func<FilePaneModel> makeLocal, Func<string, FilePaneModel?> makeRemote)
    {
        Local = local;
        left = local;
        this.makeLocal = makeLocal;
        this.makeRemote = makeRemote;
    }

    public FilePaneModel? this[PaneSide side] => side == PaneSide.Left ? Left : Right;

    /// Every connected or connecting pane.
    public IEnumerable<FilePaneModel> Remotes =>
        new[] { Left, Right }.Where(pane => pane is { IsLocal: false }).Cast<FilePaneModel>();

    public IEnumerable<FilePaneModel> Showing => new[] { Left, Right }.Where(pane => pane is not null).Cast<FilePaneModel>();

    /// The side a pane is on, if it is still showing.
    public PaneSide? SideOf(FilePaneModel pane) =>
        ReferenceEquals(Left, pane) ? PaneSide.Left : ReferenceEquals(Right, pane) ? PaneSide.Right : null;

    /// The pane with this id, for a drag that names it.
    public FilePaneModel? Pane(Guid id) => Showing.FirstOrDefault(pane => pane.Id == id);

    /// The pane across from this one.
    public FilePaneModel? Across(FilePaneModel pane) => SideOf(pane) is { } side ? this[side.Other()] : null;

    /// Shows `source` on `side`, or the picker for null. What already shows there stays as
    /// it is; a host being replaced is closed first. Returns the pane now showing, which the
    /// caller starts, or null when nothing changed.
    public FilePaneModel? Show(PaneSource? source, PaneSide side)
    {
        var current = this[side];
        if (source is not null && current?.Source == source) return null;
        FilePaneModel? next;
        if (source is null) next = null;
        else if (source.IsLocal) next = side == PaneSide.Left ? Local : rightLocal ??= makeLocal();
        else if (makeRemote(source.HostId!) is { } remote) next = remote;
        else return null;
        if (current is { IsLocal: false })
        {
            Closing?.Invoke(current);
            current.Close();
        }
        if (side == PaneSide.Left) Left = next;
        else Right = next;
        return next;
    }

    /// Closes every host, as when the vault they came from locks. The left pane goes back
    /// to this PC, the right one to the picker, as at the start.
    public void CloseRemotes()
    {
        if (Left is { IsLocal: false }) Show(PaneSource.Local, PaneSide.Left);
        if (Right is { IsLocal: false }) Show(null, PaneSide.Right);
    }
}
