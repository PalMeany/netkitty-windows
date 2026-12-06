using System.Globalization;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using NetKitty.Core.Ffi;

namespace NetKitty.Logic.Shell;

/// Ranks palette entries against what was typed: a prefix beats a word start, which beats a
/// substring, which beats letters found in order. Case and diacritics are ignored.
public static class PaletteSearch
{
    /// Null when the text does not match at all. Higher is better.
    public static int? Score(string query, string text)
    {
        var needle = Fold(query.Trim());
        if (needle.Length == 0) return 0;
        var haystack = Fold(text);
        if (haystack.StartsWith(needle, StringComparison.Ordinal)) return 1000 - haystack.Length;
        var words = haystack.Split(c => !char.IsLetterOrDigit(c));
        if (words.Any(w => w.StartsWith(needle, StringComparison.Ordinal))) return 800 - haystack.Length;
        if (haystack.Contains(needle, StringComparison.Ordinal)) return 600 - haystack.Length;
        var at = 0;
        foreach (var c in haystack)
        {
            if (c != needle[at]) continue;
            if (++at == needle.Length) return 300 - haystack.Length;
        }
        return null;
    }

    /// The best of several fields, such as a host's name, address and tags.
    public static int? Score(string query, IEnumerable<string> texts) =>
        texts.Select(t => Score(query, t)).Where(s => s is not null).DefaultIfEmpty(null).Max();

    static string Fold(string text)
    {
        var decomposed = text.ToLowerInvariant().Normalize(NormalizationForm.FormD);
        var folded = new StringBuilder(decomposed.Length);
        foreach (var c in decomposed)
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark) folded.Append(c);
        return folded.ToString().Normalize(NormalizationForm.FormC);
    }

    static string[] Split(this string text, Func<char, bool> separator)
    {
        var words = new List<string>();
        var word = new StringBuilder();
        foreach (var c in text)
        {
            if (separator(c))
            {
                if (word.Length > 0) words.Add(word.ToString());
                word.Clear();
            }
            else word.Append(c);
        }
        if (word.Length > 0) words.Add(word.ToString());
        return words.ToArray();
    }
}

public enum PaletteMode
{
    /// Ctrl+K and Ctrl+T: hosts, open tabs, recent connections, quick connect.
    Hosts,
    /// Ctrl+J: tabs, Vaults sections and actions.
    JumpTo,
}

/// One row. `Host` draws an OS badge; otherwise `Glyph` is a Segoe Fluent Icons glyph.
public sealed record PaletteEntry(string Id, string Title, Action Run)
{
    public string Subtitle { get; init; } = "";
    public string Glyph { get; init; } = "";
    public HostRecord? Host { get; init; }
    public string? Shortcut { get; init; }
}

public sealed record PaletteSection(string Title, IReadOnlyList<PaletteEntry> Entries);

/// Where the palette's rows come from. The shell fills what it knows (tabs, Vaults, lock);
/// other areas set the rest from their `Init<Area>()`.
public sealed class PaletteSources
{
    /// Opens a host in a new tab. The terminal area replaces this with its own; the default
    /// opens a tab for `ConnectionPool.Open`.
    public Action<HostRecord>? OpenHost { get; set; }

    /// A row for what was typed when it reads as an address (`user@host:port`), or null.
    /// The vault area's omnibox parser goes here.
    public Func<string, PaletteEntry?>? QuickConnect { get; set; }

    /// Shows a section of the Vaults tab: "hosts", "keychain", "forwards", "snippets",
    /// "knownHosts" or "logs". Set by the vault area.
    public Action<string>? ShowVaultSection { get; set; }

    /// More sections, for a mode and a query: saved workspaces, a pasted share link…
    public List<Func<PaletteMode, string, IEnumerable<PaletteSection>>> Extra { get; } = new();

    /// A host's group path for its subtitle ("prod / eu"), when the vault area knows it.
    public Func<HostRecord, string?>? GroupPath { get; set; }
}

/// The palette's state while it is open, as `CommandPalette` on the Mac.
public sealed partial class PaletteModel : ObservableObject
{
    readonly App.AppModel app;

    [ObservableProperty] private PaletteMode mode;
    [ObservableProperty] private string query = "";
    [ObservableProperty] private int highlighted;
    [ObservableProperty] private IReadOnlyList<PaletteSection> sections = [];

    /// The palette closed itself after running a row.
    public event Action? Dismissed;

    /// Set when the palette picks a host for someone (Split with host…): only hosts show,
    /// and the pick goes back instead of opening a tab.
    public Action<HostRecord>? PickHost { get; }
    readonly string? pickPrompt;

    public PaletteModel(App.AppModel app, PaletteMode mode, Action<HostRecord>? pickHost = null, string? pickPrompt = null)
    {
        this.app = app;
        this.mode = pickHost is null ? mode : PaletteMode.Hosts;
        PickHost = pickHost;
        this.pickPrompt = pickPrompt;
        Refresh();
    }

    public bool CanSwitchMode => PickHost is null;

    public IReadOnlyList<PaletteEntry> Flat => Sections.SelectMany(s => s.Entries).ToList();
    public PaletteEntry? Current => Flat is var flat && Highlighted >= 0 && Highlighted < flat.Count ? flat[Highlighted] : null;

    public string Placeholder => PickHost is not null ? pickPrompt ?? "Pick a host"
        : Mode == PaletteMode.Hosts ? "Search hosts or tabs" : "Search tabs";
    public string ModeKey => Shortcuts.Combo(Mode == PaletteMode.Hosts ? ShortcutAction.CommandPalette : ShortcutAction.JumpTo)?.Text ?? "";
    public string JumpKey => Shortcuts.Combo(ShortcutAction.JumpTo)?.Text ?? "";
    public string EmptyText => Query.Length == 0 ? "Nothing here yet." : "No matches.";

    partial void OnQueryChanged(string value)
    {
        Highlighted = 0;
        Refresh();
    }

    partial void OnModeChanged(PaletteMode value) => Refresh();

    public void SwitchMode(PaletteMode mode)
    {
        if (!CanSwitchMode) return;
        Query = "";
        Mode = mode;
        Highlighted = 0;
    }

    public void Move(int offset)
    {
        var count = Flat.Count;
        Highlighted = count == 0 ? 0 : Math.Clamp(Highlighted + offset, 0, count - 1);
    }

    /// Backspace in an empty field on Jump To goes back to hosts.
    public bool BackspaceInEmptyField()
    {
        if (Mode != PaletteMode.JumpTo || Query.Length > 0) return false;
        SwitchMode(PaletteMode.Hosts);
        return true;
    }

    /// Runs the highlighted row; the palette closes first.
    public bool Activate(int? index = null)
    {
        if (index is { } i) Highlighted = i;
        if (Current is not { } entry) return false;
        Dismissed?.Invoke();
        entry.Run();
        return true;
    }

    public void Refresh()
    {
        Sections = Mode == PaletteMode.Hosts ? HostSections() : JumpSections();
        OnPropertyChanged(nameof(Flat));
        OnPropertyChanged(nameof(Placeholder));
        OnPropertyChanged(nameof(EmptyText));
    }

    bool Matches(string text) => PaletteSearch.Score(Query, text) is not null;

    static string? KeyText(ShortcutAction action, int index = 0) =>
        Shortcuts.Get(action).Combos is var combos && index < combos.Count ? combos[index].Text : null;

    PaletteEntry HostEntry(HostRecord host, string prefix) => new(prefix + host.Id, host.Label, () => OpenHost(host))
    {
        Subtitle = app.Palette.GroupPath?.Invoke(host) is { Length: > 0 } path ? path : host.Address,
        Host = host,
    };

    void OpenHost(HostRecord host)
    {
        if (PickHost is { } pick) pick(host);
        else app.OpenHost(host);
    }

    List<PaletteSection> HostSections()
    {
        var result = new List<PaletteSection>();
        var picking = PickHost is not null;
        if (!picking && Query.Trim().Length > 0 && app.Palette.QuickConnect?.Invoke(Query.Trim()) is { } quick)
            result.Add(new("Quick connect", [quick]));
        var hosts = app.Vault.Hosts.ToList();
        if (Query.Length == 0)
        {
            var recent = app.Recent.Ids
                .Select(id => hosts.FirstOrDefault(h => h.Id == id))
                .OfType<HostRecord>()
                .Select(h => HostEntry(h, "recent:"))
                .ToList();
            if (recent.Count > 0) result.Add(new("Recent connections", recent));
        }
        if (!picking)
            foreach (var extra in app.Palette.Extra)
                result.AddRange(extra(PaletteMode.Hosts, Query).Where(s => s.Entries.Count > 0));
        var ranked = hosts
            .Select(h => (Host: h, Score: PaletteSearch.Score(Query, new[] { h.Label, h.Address }.Concat(h.Tags))))
            .Where(x => x.Score is not null)
            .OrderByDescending(x => x.Score)
            .ThenBy(x => x.Host.Label, StringComparer.CurrentCultureIgnoreCase)
            .Take(Query.Length == 0 ? 10 : 24)
            .Select(x => HostEntry(x.Host, "host:"))
            .ToList();
        if (ranked.Count > 0) result.Add(new("Hosts", ranked));
        if (picking) return result;
        var tabs = app.Tabs.Sessions
            .Where(t => Query.Length == 0 || Matches(t.DisplayTitle))
            .Select(t => new PaletteEntry("tab:" + t.Id, t.DisplayTitle, () => app.Tabs.Select(t)) { Subtitle = "Open tab" })
            .ToList();
        if (tabs.Count > 0) result.Add(new("Tabs", tabs));
        if (app.Commands.CanPerform(ShortcutAction.NewLocalTerminal)
            && (Query.Length == 0 || "local terminal".Contains(Query.Trim().ToLowerInvariant())))
        {
            result.Add(new("Local", [
                new("local", "Local Terminal", () => app.Commands.Perform(ShortcutAction.NewLocalTerminal))
                {
                    Subtitle = "A shell on this PC", Glyph = "", Shortcut = KeyText(ShortcutAction.NewLocalTerminal),
                },
            ]));
        }
        return result;
    }

    List<PaletteSection> JumpSections()
    {
        var tabs = new List<PaletteEntry>
        {
            new("vaults", "Vaults", app.Tabs.ShowVaults) { Glyph = "", Shortcut = KeyText(ShortcutAction.SelectTab, 0) },
            new("sftp", "SFTP", app.Tabs.ShowSftp) { Glyph = "", Shortcut = KeyText(ShortcutAction.SelectTab, 1) },
        };
        var sessions = app.Tabs.Sessions.ToList();
        for (var i = 0; i < sessions.Count; i++)
        {
            var tab = sessions[i];
            // Ctrl+3…Ctrl+8 are the first six session tabs; Ctrl+9 is always the last one.
            var key = i < 6 ? KeyText(ShortcutAction.SelectTab, i + 2) : i == sessions.Count - 1 ? KeyText(ShortcutAction.SelectTab, 8) : null;
            tabs.Add(new("tab:" + tab.Id, tab.DisplayTitle, () => app.Tabs.Select(tab)) { Shortcut = key });
        }

        var local = new List<PaletteEntry>();
        if (app.Commands.CanPerform(ShortcutAction.NewLocalTerminal))
            local.Add(new("jump:local", "Local Terminal", () => app.Commands.Perform(ShortcutAction.NewLocalTerminal))
            {
                Glyph = "", Shortcut = KeyText(ShortcutAction.NewLocalTerminal),
            });

        var go = new (string Title, string Glyph, string Section, ShortcutAction? Key)[]
        {
            ("Hosts", "", "hosts", null),
            ("Keychain", "", "keychain", null),
            ("Port Forwarding", "", "forwards", ShortcutAction.ShowPortForwarding),
            ("Snippets", "", "snippets", ShortcutAction.ShowSnippets),
            ("Known Hosts", "", "knownHosts", null),
            ("Logs", "", "logs", null),
        }.Select(g => new PaletteEntry("go:" + g.Section, g.Title, () =>
        {
            app.Tabs.ShowVaults();
            app.Palette.ShowVaultSection?.Invoke(g.Section);
        })
        {
            Subtitle = "Vaults", Glyph = g.Glyph, Shortcut = g.Key is { } k ? KeyText(k) : null,
        }).ToList();

        var actions = new List<PaletteEntry>();
        void Action(string id, string title, string glyph, ShortcutAction action, bool needsKey = true)
        {
            if (!app.Commands.CanPerform(action)) return;
            actions.Add(new(id, title, () => app.Commands.Perform(action))
            {
                Glyph = glyph, Shortcut = needsKey ? KeyText(action) : null,
            });
        }
        Action("new-host", "New Host", "", ShortcutAction.NewHost);
        Action("new-group", "New Group", "", ShortcutAction.NewGroup);
        Action("save-workspace", "Save Workspace…", "", ShortcutAction.SaveWorkspace);
        Action("sync-now", "Sync Now", "", ShortcutAction.SyncNow);
        Action("settings", "Settings", "", ShortcutAction.Settings);
        Action("lock", "Lock NetKitty", "", ShortcutAction.Lock);

        var result = new List<PaletteSection>
        {
            new("Tabs", tabs.Where(e => Matches(e.Title)).ToList()),
            new("Quick connect", local.Where(e => Matches(e.Title)).ToList()),
            new("Go to", go.Where(e => Matches(e.Title)).ToList()),
            new("Actions", actions.Where(e => Matches(e.Title)).ToList()),
        };
        foreach (var extra in app.Palette.Extra) result.AddRange(extra(PaletteMode.JumpTo, Query));
        return result.Where(s => s.Entries.Count > 0).ToList();
    }
}
