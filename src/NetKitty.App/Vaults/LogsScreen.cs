using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using NetKitty.Core.Ffi;
using NetKitty.Logic.Vault;

namespace NetKitty.App.Vaults;

/// Vaults → Logs: the connections made from this PC, newest first, as Termius lists them.
/// Double-click or Enter connects again; the pencil or E opens the host.
sealed class LogsScreen : ScreenBase
{
    readonly VaultsView view;
    readonly TextBlock count;
    readonly Button clear;
    Guid? selection;

    const double DateWidth = 130, DurationWidth = 100, ResultWidth = 170, ActionsWidth = 64;

    public LogsScreen(VaultContext context, VaultsView view) : base(context)
    {
        this.view = view;
        count = Nk.Text("", Nk.FontCaption, "NkTextSecondaryBrush");
        var left = Nk.Row(Nk.SpaceSm, Nk.Text("Connection log", Nk.FontTitle, semibold: true), count);
        SetToolbar(left, "Search the log", "logsSearch");
        clear = Nk.Toolbar(Nk.GlyphDelete, "Clear Log", ClearLog, "clearLogs");
        SetTrailing(clear);
    }

    ConnectionHistory History => C.App.History;

    protected override IEnumerable<UIElement?> Build()
    {
        var all = History.Records;
        count.Text = all.Count == 0 ? "" : all.Count == 1 ? "1 entry" : $"{all.Count} entries";
        clear.IsEnabled = all.Count > 0;
        if (all.Count == 0)
        {
            yield return Nk.EmptyState(Nk.GlyphHistory, "No connections yet",
                "Each connection you open shows up here: when, to which host, for how long and how it ended. The log stays on this PC.");
            yield break;
        }
        var records = History.Matching(Query);
        if (records.Count == 0)
        {
            yield return Nk.EmptyState(Nk.GlyphSearch, "Nothing matches", "Try another host, address, user or result.");
            yield break;
        }
        yield return Header();
        var list = Nk.Column(2);
        foreach (var record in records) list.Children.Add(Row(record));
        yield return list;
    }

    UIElement Header()
    {
        TextBlock H(string text)
        {
            var block = Nk.Text(text, Nk.FontCaption, "NkTextSecondaryBrush");
            block.FontWeight = FontWeights.Medium;
            return block;
        }
        var grid = Nk.Columns($"{DateWidth},*,{DurationWidth},{ResultWidth},{ActionsWidth}", H("Date"), H("Host"), H("Duration"), H("Result"), new Border());
        grid.ColumnSpacing = Nk.SpaceMd;
        grid.Padding = Nk.T(Nk.SpaceMd, 0);
        grid.Height = 36;
        return grid;
    }

    UIElement Row(ConnectionRecord record)
    {
        var host = record.HostId.Length == 0 ? null : C.Vault.Host(record.HostId);
        var canEdit = host is not null;
        var canConnect = CanConnect(record);
        var date = Nk.Column(2, Nk.Text(record.DateText()), Nk.Text(record.TimeRange(), Nk.FontCaption, "NkTextSecondaryBrush"));
        var badge = host is not null ? Nk.HostBadge(host, 28)
            : Nk.SymbolBadge(record.HostId.Length == 0 ? Nk.GlyphLightning : Nk.GlyphServer, size: 28);
        var line = string.Join(", ", new[] { record.ProtocolText, record.Username }.Where(s => !string.IsNullOrEmpty(s))) + " · " + record.Address;
        var hostColumn = Nk.Columns("auto,*", badge, Nk.Column(2, Nk.Text(host?.Label ?? record.HostLabel), Nk.Text(line, Nk.FontCaption, "NkTextSecondaryBrush")));
        var duration = Nk.Text(record.DurationText() ?? "—", Nk.FontCaption, "NkTextSecondaryBrush");
        var actions = Nk.Row(0);
        var connect = Nk.IconButton(Nk.GlyphConnect, "Connect", () => Connect(record), "logConnect", "NkTextPrimaryBrush");
        connect.IsEnabled = canConnect;
        var edit = Nk.IconButton(Nk.GlyphEdit, "Edit Host", () => Edit(record), "logEdit", "NkTextPrimaryBrush");
        edit.IsEnabled = canEdit;
        actions.Children.Add(connect);
        actions.Children.Add(edit);
        actions.Opacity = 0;
        var grid = Nk.Columns($"{DateWidth},*,{DurationWidth},{ResultWidth},{ActionsWidth}", date, hostColumn, duration, Result(record), actions);
        grid.ColumnSpacing = Nk.SpaceMd;
        var selected = selection == record.Id;
        var frame = new Border
        {
            Child = grid,
            Padding = Nk.T(Nk.SpaceMd, Nk.SpaceSm),
            CornerRadius = new CornerRadius(Nk.RadiusLg),
            Background = selected ? Nk.B("NkBgSelectedBrush") : Nk.Transparent,
        }.Id("logRow");
        frame.PointerEntered += (_, _) =>
        {
            actions.Opacity = 1;
            if (!selected) frame.Background = Nk.B("NkBgHoverBrush");
        };
        frame.PointerExited += (_, _) =>
        {
            actions.Opacity = 0;
            if (!selected) frame.Background = Nk.Transparent;
        };
        frame.Tapped += (_, e) =>
        {
            e.Handled = true;
            selection = record.Id;
            Refresh();
            View.Focus(FocusState.Programmatic);
        };
        frame.DoubleTapped += (_, _) => Connect(record);
        frame.ContextFlyout = Nk.Menu(
            Nk.Item("Connect", () => Connect(record), Nk.GlyphConnect, canConnect),
            Nk.Item("Edit Host", () => Edit(record), Nk.GlyphEdit, canEdit),
            Nk.Separator(),
            Nk.Item("Copy Address", () => Nk.CopyText(record.Address), Nk.GlyphCopy));
        return frame;
    }

    static UIElement Result(ConnectionRecord record)
    {
        var (glyph, brush) = record.Outcome switch
        {
            ConnectionOutcome.Connected => (Nk.GlyphCheck, "NkAccentSuccessBrush"),
            ConnectionOutcome.Connecting => (Nk.GlyphSync, "NkTextSecondaryBrush"),
            ConnectionOutcome.Failed or ConnectionOutcome.Dropped => (Nk.GlyphWarning, "NkAccentDangerBrush"),
            ConnectionOutcome.Interrupted => (Nk.GlyphWarning, "NkAccentWarningBrush"),
            _ => (Nk.GlyphCheck, "NkTextTertiaryBrush"),
        };
        var column = Nk.Column(2, Nk.Row(4, Nk.Icon(glyph, 11, brush), Nk.Text(record.ResultTitle, Nk.FontCaption)));
        if (record.Reason is { } reason) column.Children.Add(Nk.Text(reason, Nk.FontMicro, "NkTextSecondaryBrush").Tip(reason));
        if (record.Warnings is { Count: > 0 } warnings)
            column.Children.Add(Nk.Text(Words.Counted(warnings.Count, "warning"), Nk.FontMicro, "NkAccentWarningBrush").Tip(string.Join("\n", warnings)));
        return column;
    }

    bool CanConnect(ConnectionRecord record) =>
        (record.HostId.Length > 0 && (C.Vault.Host(record.HostId) is not null || (C.Vault.SerialHost(record.HostId) is not null && VaultHooks.OpenSerial is not null)))
        || (VaultHooks.QuickConnect is not null && QuickTarget(record) is not null);

    static QuickConnectTarget? QuickTarget(ConnectionRecord record) =>
        record.QuickConnect is { } line ? QuickConnectTarget.Parse(line, allowsBareName: true) : null;

    /// The same host again, as it was opened: files for an SFTP-only visit, else a terminal.
    void Connect(ConnectionRecord record)
    {
        if (C.Vault.Host(record.HostId) is { } host)
        {
            if (record.ProtocolText == "sftp" && VaultHooks.OpenSftp is { } sftp) sftp(host);
            else C.Connect(host);
        }
        else if (C.Vault.SerialHost(record.HostId) is { } serial)
        {
            VaultHooks.OpenSerial?.Invoke(serial);
        }
        else if (QuickTarget(record) is { } target && VaultHooks.QuickConnect is { } quick)
        {
            if (quick(target) is { } problem) _ = Dialogs.Inform(C.Root, "Can’t connect", problem);
        }
    }

    void Edit(ConnectionRecord record)
    {
        if (C.Vault.Host(record.HostId) is not null) view.EditHost(record.HostId);
    }

    protected override void OnKey(object sender, KeyRoutedEventArgs e)
    {
        if (selection is not { } id || History.Records.FirstOrDefault(r => r.Id == id) is not { } record) return;
        if (e.Key == Windows.System.VirtualKey.Enter) Connect(record);
        else if (e.Key == Windows.System.VirtualKey.E) Edit(record);
        else return;
        e.Handled = true;
    }

    async void ClearLog()
    {
        if (!await Dialogs.Confirm(C.Root, "Clear the connection log?", "Every entry on this PC goes. Your hosts stay as they are.", "Clear")) return;
        History.Clear();
        selection = null;
    }
}

/// Edits that lost to another device's, kept so that either can be put back.
sealed class ConflictsScreen : ScreenBase
{
    public ConflictsScreen(VaultContext context) : base(context)
    {
        SetToolbar(Nk.Text("Conflicts", Nk.FontTitle, semibold: true), null, "");
    }

    protected override IEnumerable<UIElement?> Build()
    {
        if (C.Vault.Conflicts.Count == 0)
        {
            yield return Nk.EmptyState(Nk.GlyphCheck, "No conflicts", "When an edit here and one on another device collide, both are kept and listed here.");
            yield break;
        }
        foreach (var conflict in C.Vault.Conflicts)
        {
            var name = C.Vault.Host(conflict.ItemId)?.Label ?? C.Vault.Group(conflict.ItemId)?.Name
                ?? C.Vault.Identity(conflict.ItemId)?.Label ?? C.Vault.SshKey(conflict.ItemId)?.Label
                ?? C.Vault.Snippet(conflict.ItemId)?.Label ?? conflict.Kind;
            var when = DateTimeOffset.FromUnixTimeMilliseconds((long)conflict.RecordedAtMs).ToLocalTime().ToString("d MMM yyyy, HH:mm");
            var local = conflict.Direction == ConflictDirection.LocalLost;
            var summary = local
                ? "Your edit on this PC lost to one from another device. That edit is current, and yours is kept here."
                : "An edit from another device lost to yours. Your edit is current, and the other one is kept here.";
            var restore = Nk.Primary(local ? "Restore My Edit" : "Use the Other Edit",
                () => C.Run(() => C.Vault.RestoreConflict(conflict.ConflictId)), "restoreConflict");
            var keep = Nk.Neutral(local ? "Keep the Other Edit" : "Keep My Edit",
                () => C.Run(() => C.Vault.DismissConflict(conflict.ConflictId)), "dismissConflict");
            yield return InspectorPanel.Section($"{name} ({conflict.Kind})",
                Nk.Caption(when, "NkTextTertiaryBrush"), Nk.Caption(summary), Nk.Row(Nk.SpaceSm, restore, keep)).Id("conflictCard");
        }
    }
}
