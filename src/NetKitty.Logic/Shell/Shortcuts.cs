namespace NetKitty.Logic.Shell;

[Flags]
public enum KeyModifiers { None = 0, Ctrl = 1, Alt = 2, Shift = 4 }

/// A key with its modifiers. No WinUI here: `Key` is a name ("T", "1", "[", "Tab", "Left",
/// "PageUp", "F3", "Enter"), the app turns a VirtualKey into one with `FromVirtualKey`, and
/// Settings draws it as keycaps.
public readonly record struct KeyCombo(string Key, KeyModifiers Modifiers = KeyModifiers.Ctrl)
{
    /// Modifiers in the order Windows writes them: Ctrl+Alt+Shift.
    public IReadOnlyList<string> Caps
    {
        get
        {
            var caps = new List<string>();
            if (Modifiers.HasFlag(KeyModifiers.Ctrl)) caps.Add("Ctrl");
            if (Modifiers.HasFlag(KeyModifiers.Alt)) caps.Add("Alt");
            if (Modifiers.HasFlag(KeyModifiers.Shift)) caps.Add("Shift");
            caps.Add(Key);
            return caps;
        }
    }

    /// As a menu or a tooltip shows it: "Ctrl+Shift+T".
    public string Text => string.Join("+", Caps);
    public override string ToString() => Text;

    /// The combo for a Windows virtual-key code, or null for a key no shortcut uses.
    public static KeyCombo? FromVirtualKey(int virtualKey, KeyModifiers modifiers) =>
        KeyName(virtualKey) is { } name ? new KeyCombo(name, modifiers) : null;

    static string? KeyName(int vk) => vk switch
    {
        >= 0x41 and <= 0x5A => ((char)vk).ToString(),
        >= 0x30 and <= 0x39 => ((char)vk).ToString(),
        >= 0x60 and <= 0x69 => ((char)('0' + vk - 0x60)).ToString(), // numpad digits
        >= 0x70 and <= 0x7B => $"F{vk - 0x6F}",
        0x08 => "Backspace",
        0x09 => "Tab",
        0x0D => "Enter",
        0x1B => "Esc",
        0x21 => "PageUp",
        0x22 => "PageDown",
        0x23 => "End",
        0x24 => "Home",
        0x25 => "Left",
        0x26 => "Up",
        0x27 => "Right",
        0x28 => "Down",
        0x2E => "Delete",
        0xBB or 0x6B => "=", // the = / + key, and numpad +
        0xBD or 0x6D => "-",
        0xBC => ",",
        0xBE => ".",
        0xDB => "[",
        0xDD => "]",
        0xC0 => "`",
        _ => null,
    };
}

/// Every command that has, or could have, a key. The order is the order in Settings.
public enum ShortcutAction
{
    // General
    CommandPalette, JumpTo, NewHost, NewGroup, Settings, SyncNow, Lock, Quit,
    // Tabs
    NewTab, NewLocalTerminal, CloseTab, ReopenClosedTab, DuplicateTab, NextTab, PreviousTab,
    MoveTabLeft, MoveTabRight, SelectTab,
    // Terminal
    Copy, Paste, SelectAll, Find, FindNext, FindPrevious, ClearScreen,
    ScrollToTop, ScrollToBottom, PageUp, PageDown, BiggerText, SmallerText, ActualSize,
    SidePanel, Reconnect, Disconnect,
    // Split
    SplitRight, SplitDown, SplitWithHost, NextPane, PreviousPane, FocusPane, MaximizePane,
    MovePaneToNewTab, Broadcast, SaveWorkspace,
    // SFTP
    OpenFiles, ShowSftp,
    // Navigation
    ShowVaults, ShowPortForwarding, ShowSnippets, ShowLogs, ConnectToSelection, EditSelection,
    RemoveSelection,
}

/// Where a key works. Keys within `App` all differ, and no narrower scope reuses one of them.
public enum ShortcutScope
{
    /// The main window takes it wherever the focus is, a terminal included. The terminal
    /// view hands these to `ShellCommands` rather than to the shell.
    App,
    /// The terminal view handles it while it has the focus; anywhere else the key does
    /// nothing. Ctrl+Shift+C is copy there, Ctrl+C stays the shell's.
    Terminal,
    /// Only outside a terminal, because the shell needs the key (Ctrl+N is next-history).
    OutsideTerminal,
    /// On a list of hosts on Vaults, while it has the focus.
    HostList,
    /// Windows supplies it. Listed, not set.
    System,
}

public enum ShortcutGroup { General, Tabs, Terminal, Split, Sftp, Navigation }

public sealed record Shortcut(
    ShortcutAction Action, string Title, ShortcutGroup Group, ShortcutScope Scope,
    IReadOnlyList<KeyCombo> Combos, string? FamilyKey)
{
    /// "Ctrl+Shift+T", "Ctrl+1…9", or "—" for an action with no key.
    public string KeysText => FamilyKey is { } family && Combos.Count > 0
        ? string.Join("+", Combos[0].Caps.Take(Combos[0].Caps.Count - 1).Append(family))
        : Combos.Count == 0 ? "—" : string.Join(" or ", Combos.Select(c => c.Text));
}

/// The one list of keys, as `Shortcuts` on the Mac with Ctrl where the Mac has ⌘ and Alt
/// for ⌥. Where Ctrl+letter is a key the shell lives on (Ctrl+D, Ctrl+R, Ctrl+B, Ctrl+L,
/// Ctrl+P) the Windows key takes Shift as well, as Windows Terminal does. The window's key
/// handling and Settings → Shortcuts both read this table, so the two can't disagree.
public static class Shortcuts
{
    const KeyModifiers C = KeyModifiers.Ctrl;
    const KeyModifiers CS = KeyModifiers.Ctrl | KeyModifiers.Shift;
    const KeyModifiers CA = KeyModifiers.Ctrl | KeyModifiers.Alt;
    const KeyModifiers AS = KeyModifiers.Alt | KeyModifiers.Shift;

    static KeyCombo K(string key, KeyModifiers modifiers = C) => new(key, modifiers);

    static Shortcut E(ShortcutAction action, string title, ShortcutGroup group, KeyCombo[] combos,
        ShortcutScope scope = ShortcutScope.App, string? family = null) =>
        new(action, title, group, scope, combos, family);

    public static IReadOnlyList<Shortcut> All { get; } =
    [
        E(ShortcutAction.CommandPalette, "Command palette", ShortcutGroup.General, [K("K")]),
        E(ShortcutAction.JumpTo, "Jump to", ShortcutGroup.General, [K("J")]),
        E(ShortcutAction.NewHost, "New host", ShortcutGroup.General, [K("N")], ShortcutScope.OutsideTerminal),
        E(ShortcutAction.NewGroup, "New group", ShortcutGroup.General, [K("N", CS)], ShortcutScope.OutsideTerminal),
        E(ShortcutAction.Settings, "Settings", ShortcutGroup.General, [K(",")]),
        E(ShortcutAction.SyncNow, "Sync now", ShortcutGroup.General, [K("S", CA)]),
        E(ShortcutAction.Lock, "Lock NetKitty", ShortcutGroup.General, [K("L", CS)]),
        E(ShortcutAction.Quit, "Quit NetKitty", ShortcutGroup.General, [K("F4", KeyModifiers.Alt)], ShortcutScope.System),

        E(ShortcutAction.NewTab, "New tab", ShortcutGroup.Tabs, [K("T")]),
        E(ShortcutAction.NewLocalTerminal, "Open local terminal", ShortcutGroup.Tabs, [K("T", CA)]),
        E(ShortcutAction.CloseTab, "Close tab or pane", ShortcutGroup.Tabs, [K("W")]),
        E(ShortcutAction.ReopenClosedTab, "Reopen closed tab", ShortcutGroup.Tabs, [K("T", CS)]),
        E(ShortcutAction.DuplicateTab, "Duplicate tab", ShortcutGroup.Tabs, [K("D", CS)]),
        E(ShortcutAction.NextTab, "Next tab", ShortcutGroup.Tabs, [K("]", CS), K("Tab")]),
        E(ShortcutAction.PreviousTab, "Previous tab", ShortcutGroup.Tabs, [K("[", CS), K("Tab", CS)]),
        E(ShortcutAction.MoveTabLeft, "Move tab left", ShortcutGroup.Tabs, [K("PageUp", CS)]),
        E(ShortcutAction.MoveTabRight, "Move tab right", ShortcutGroup.Tabs, [K("PageDown", CS)]),
        E(ShortcutAction.SelectTab, "Switch to tab 1–9", ShortcutGroup.Tabs,
            Enumerable.Range(1, 9).Select(n => K(n.ToString())).ToArray(), family: "1…9"),

        E(ShortcutAction.Copy, "Copy", ShortcutGroup.Terminal, [K("C", CS)], ShortcutScope.Terminal),
        E(ShortcutAction.Paste, "Paste", ShortcutGroup.Terminal, [K("V", CS)], ShortcutScope.Terminal),
        E(ShortcutAction.SelectAll, "Select all", ShortcutGroup.Terminal, [K("A", CS)], ShortcutScope.Terminal),
        E(ShortcutAction.Find, "Find", ShortcutGroup.Terminal, [K("F")]),
        E(ShortcutAction.FindNext, "Find next", ShortcutGroup.Terminal, [K("F3", KeyModifiers.None)], ShortcutScope.Terminal),
        E(ShortcutAction.FindPrevious, "Find previous", ShortcutGroup.Terminal, [K("F3", KeyModifiers.Shift)], ShortcutScope.Terminal),
        E(ShortcutAction.ClearScreen, "Clear screen", ShortcutGroup.Terminal, [K("K", CS)], ShortcutScope.Terminal),
        E(ShortcutAction.ScrollToTop, "Scroll to top", ShortcutGroup.Terminal, [K("Home", CS)], ShortcutScope.Terminal),
        E(ShortcutAction.ScrollToBottom, "Scroll to bottom", ShortcutGroup.Terminal, [K("End", CS)], ShortcutScope.Terminal),
        E(ShortcutAction.PageUp, "Page up", ShortcutGroup.Terminal, [K("PageUp", KeyModifiers.Shift)], ShortcutScope.Terminal),
        E(ShortcutAction.PageDown, "Page down", ShortcutGroup.Terminal, [K("PageDown", KeyModifiers.Shift)], ShortcutScope.Terminal),
        E(ShortcutAction.BiggerText, "Bigger text", ShortcutGroup.Terminal, [K("=")], ShortcutScope.Terminal),
        E(ShortcutAction.SmallerText, "Smaller text", ShortcutGroup.Terminal, [K("-")], ShortcutScope.Terminal),
        E(ShortcutAction.ActualSize, "Actual size", ShortcutGroup.Terminal, [K("0", CA)], ShortcutScope.Terminal),
        E(ShortcutAction.SidePanel, "Show or hide the side panel", ShortcutGroup.Terminal, [K(".")]),
        E(ShortcutAction.Reconnect, "Reconnect", ShortcutGroup.Terminal, [K("R", CS)]),
        E(ShortcutAction.Disconnect, "Disconnect", ShortcutGroup.Terminal, []),

        E(ShortcutAction.SplitRight, "Split right", ShortcutGroup.Split, [K("=", AS)]),
        E(ShortcutAction.SplitDown, "Split down", ShortcutGroup.Split, [K("-", AS)]),
        E(ShortcutAction.SplitWithHost, "Split with host", ShortcutGroup.Split, []),
        E(ShortcutAction.NextPane, "Next pane", ShortcutGroup.Split, [K("F6", KeyModifiers.None)]),
        E(ShortcutAction.PreviousPane, "Previous pane", ShortcutGroup.Split, [K("F6", KeyModifiers.Shift)]),
        E(ShortcutAction.FocusPane, "Move focus between panes", ShortcutGroup.Split,
            new[] { "Left", "Right", "Up", "Down" }.Select(k => K(k, CA)).ToArray(), family: "arrows"),
        E(ShortcutAction.MaximizePane, "Maximize pane", ShortcutGroup.Split, [K("Enter", CS)]),
        E(ShortcutAction.MovePaneToNewTab, "Move pane to new tab", ShortcutGroup.Split, []),
        E(ShortcutAction.Broadcast, "Broadcast input", ShortcutGroup.Split, [K("B", CS)]),
        E(ShortcutAction.SaveWorkspace, "Save workspace", ShortcutGroup.Split, [K("S")]),

        E(ShortcutAction.OpenFiles, "Open SFTP for this host", ShortcutGroup.Sftp, [K("O", CS)]),
        E(ShortcutAction.ShowSftp, "Show SFTP", ShortcutGroup.Sftp, []),

        E(ShortcutAction.ShowVaults, "Show Vaults", ShortcutGroup.Navigation, [K("0")], ShortcutScope.OutsideTerminal),
        E(ShortcutAction.ShowPortForwarding, "Open Port Forwarding", ShortcutGroup.Navigation, [K("P", CS)]),
        E(ShortcutAction.ShowSnippets, "Open Snippets", ShortcutGroup.Navigation, [K("S", CS)]),
        E(ShortcutAction.ShowLogs, "Open Logs", ShortcutGroup.Navigation, []),
        E(ShortcutAction.ConnectToSelection, "Connect to the selected host", ShortcutGroup.Navigation,
            [K("Enter", KeyModifiers.None)], ShortcutScope.HostList),
        E(ShortcutAction.EditSelection, "Edit the selected card", ShortcutGroup.Navigation,
            [K("E", KeyModifiers.None)], ShortcutScope.HostList),
        E(ShortcutAction.RemoveSelection, "Remove the selected card", ShortcutGroup.Navigation,
            [K("Delete", KeyModifiers.None)], ShortcutScope.HostList),
    ];

    static readonly Dictionary<ShortcutAction, Shortcut> byAction = All.ToDictionary(s => s.Action);

    public static Shortcut Get(ShortcutAction action) => byAction[action];

    /// The key of an action with one, or null.
    public static KeyCombo? Combo(ShortcutAction action) =>
        byAction[action].Combos is { Count: > 0 } combos ? combos[0] : null;

    /// For a tooltip: "New tab (Ctrl+T)".
    public static string Help(string title, ShortcutAction action) =>
        Combo(action) is { } combo ? $"{title} ({combo.Text})" : title;

    /// The key as it works while a terminal has the focus. There a plain Ctrl+letter belongs
    /// to the shell (Ctrl+W deletes a word, Ctrl+K kills to the end of the line, Ctrl+S stops
    /// output), so the app's Ctrl+letter keys take Shift as well, as in Windows Terminal:
    /// Ctrl+Shift+T, Ctrl+Shift+W, Ctrl+Shift+K. Other keys are unchanged.
    public static KeyCombo InTerminal(KeyCombo combo) =>
        combo.Modifiers == KeyModifiers.Ctrl && combo.Key is { Length: 1 } key && char.IsAsciiLetterUpper(key[0])
            ? combo with { Modifiers = KeyModifiers.Ctrl | KeyModifiers.Shift }
            : combo;

    /// The action a key press means, and which of the action's keys it was (Ctrl+3 is
    /// `SelectTab` at 2). `inTerminal` says whether a terminal has the focus: the shell keeps
    /// the `OutsideTerminal` keys then, the app's Ctrl+letter keys move to Ctrl+Shift+letter
    /// (`InTerminal`), and the `Terminal` keys come from the terminal's own view. A moved key
    /// wins over an app key that already was Ctrl+Shift+letter (Ctrl+Shift+T is New tab in a
    /// terminal, not Reopen closed tab); that one is then reached from the palette or a menu.
    public static (ShortcutAction Action, int Index)? Match(KeyCombo combo, bool inTerminal)
    {
        if (inTerminal)
        {
            foreach (var shortcut in All.Where(s => s.Scope == ShortcutScope.App))
                for (var i = 0; i < shortcut.Combos.Count; i++)
                    if (InTerminal(shortcut.Combos[i]) is var moved && moved != shortcut.Combos[i] && moved == combo)
                        return (shortcut.Action, i);
        }
        foreach (var shortcut in All)
        {
            var applies = shortcut.Scope switch
            {
                ShortcutScope.App => true,
                ShortcutScope.OutsideTerminal => !inTerminal,
                ShortcutScope.Terminal => inTerminal,
                _ => false,
            };
            if (!applies) continue;
            for (var i = 0; i < shortcut.Combos.Count; i++)
                if ((inTerminal && shortcut.Scope == ShortcutScope.App ? InTerminal(shortcut.Combos[i]) : shortcut.Combos[i]) == combo)
                    return (shortcut.Action, i);
        }
        return null;
    }

    /// Every key the terminal view hands to the app instead of the shell.
    public static IReadOnlyList<KeyCombo> KeysInTerminal { get; } = All
        .Where(s => s.Scope is ShortcutScope.App or ShortcutScope.Terminal)
        .SelectMany(s => s.Combos.Select(c => s.Scope == ShortcutScope.App ? InTerminal(c) : c))
        .Distinct().ToList();

    public static string GroupTitle(ShortcutGroup group) => group switch
    {
        ShortcutGroup.Sftp => "SFTP",
        _ => group.ToString(),
    };

    /// The table in Settings, group by group.
    public static IEnumerable<(ShortcutGroup Group, IReadOnlyList<Shortcut> Shortcuts)> Groups =>
        Enum.GetValues<ShortcutGroup>().Select(g => (g, (IReadOnlyList<Shortcut>)All.Where(s => s.Group == g).ToList()));
}
