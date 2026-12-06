using NetKitty.Logic.Shell;
using Xunit;

namespace NetKitty.Tests.Shell;

public class ShortcutsTests
{
    [Fact]
    public void EveryActionIsListedOnce()
    {
        Assert.Equal(Enum.GetValues<ShortcutAction>().Length, Shortcuts.All.Count);
        Assert.Equal(Shortcuts.All.Count, Shortcuts.All.Select(s => s.Action).Distinct().Count());
    }

    [Fact]
    public void KeysThatWorkTogetherNeverClash()
    {
        // In a terminal: App and Terminal keys together; outside one: App and OutsideTerminal.
        foreach (var scopes in new[] {
            new[] { ShortcutScope.App, ShortcutScope.Terminal },
            new[] { ShortcutScope.App, ShortcutScope.OutsideTerminal },
            new[] { ShortcutScope.App, ShortcutScope.HostList } })
        {
            var combos = Shortcuts.All.Where(s => scopes.Contains(s.Scope)).SelectMany(s => s.Combos).ToList();
            var clashes = combos.GroupBy(c => c).Where(g => g.Count() > 1).Select(g => g.Key.Text).ToList();
            Assert.True(clashes.Count == 0, string.Join(", ", clashes));
        }
    }

    [Fact]
    public void LeavesTheShellsControlKeysAlone()
    {
        // Ctrl+letter keys a shell lives on must not be taken while a terminal has the focus.
        foreach (var letter in "ABCDEFJKLNPRSTUWZ")
            Assert.Null(Shortcuts.Match(new KeyCombo(letter.ToString()), inTerminal: true));
        Assert.DoesNotContain(Shortcuts.KeysInTerminal, c => c.Modifiers == KeyModifiers.Ctrl && c.Key.Length == 1 && char.IsAsciiLetter(c.Key[0]));
    }

    [Fact]
    public void InATerminalTheAppsCtrlLetterKeysTakeShift()
    {
        var cs = KeyModifiers.Ctrl | KeyModifiers.Shift;
        Assert.Equal(ShortcutAction.NewTab, Shortcuts.Match(new KeyCombo("T", cs), true)!.Value.Action);
        Assert.Equal(ShortcutAction.CloseTab, Shortcuts.Match(new KeyCombo("W", cs), true)!.Value.Action);
        Assert.Equal(ShortcutAction.CommandPalette, Shortcuts.Match(new KeyCombo("K", cs), true)!.Value.Action);
        Assert.Equal(ShortcutAction.Find, Shortcuts.Match(new KeyCombo("F", cs), true)!.Value.Action);
        Assert.Equal(ShortcutAction.SaveWorkspace, Shortcuts.Match(new KeyCombo("S", cs), true)!.Value.Action);
        // Outside a terminal Ctrl+Shift+T stays Reopen closed tab.
        Assert.Equal(ShortcutAction.ReopenClosedTab, Shortcuts.Match(new KeyCombo("T", cs), false)!.Value.Action);
        Assert.Equal(ShortcutAction.NewTab, Shortcuts.Match(new KeyCombo("T"), false)!.Value.Action);
    }

    [Fact]
    public void TheRequiredKeysAreThere()
    {
        Assert.Equal(ShortcutAction.NewTab, Shortcuts.Match(new KeyCombo("T"), false)!.Value.Action);
        Assert.Equal(ShortcutAction.CloseTab, Shortcuts.Match(new KeyCombo("W"), false)!.Value.Action);
        Assert.Equal(ShortcutAction.CommandPalette, Shortcuts.Match(new KeyCombo("K"), false)!.Value.Action);
        Assert.Equal(ShortcutAction.JumpTo, Shortcuts.Match(new KeyCombo("J"), false)!.Value.Action);
        Assert.Equal(ShortcutAction.NextTab, Shortcuts.Match(new KeyCombo("Tab"), true)!.Value.Action);
        Assert.Equal(ShortcutAction.PreviousTab,
            Shortcuts.Match(new KeyCombo("[", KeyModifiers.Ctrl | KeyModifiers.Shift), false)!.Value.Action);
        var third = Shortcuts.Match(new KeyCombo("3"), true)!.Value;
        Assert.Equal((ShortcutAction.SelectTab, 2), third);
        Assert.Equal(ShortcutAction.Copy,
            Shortcuts.Match(new KeyCombo("C", KeyModifiers.Ctrl | KeyModifiers.Shift), true)!.Value.Action);
        Assert.Null(Shortcuts.Match(new KeyCombo("C", KeyModifiers.Ctrl | KeyModifiers.Shift), false));
        Assert.Null(Shortcuts.Match(new KeyCombo("N"), true));
        Assert.Equal(ShortcutAction.NewHost, Shortcuts.Match(new KeyCombo("N"), false)!.Value.Action);
    }

    [Fact]
    public void ReadsVirtualKeys()
    {
        Assert.Equal(new KeyCombo("T"), KeyCombo.FromVirtualKey(0x54, KeyModifiers.Ctrl));
        Assert.Equal(new KeyCombo("[", KeyModifiers.Ctrl | KeyModifiers.Shift),
            KeyCombo.FromVirtualKey(0xDB, KeyModifiers.Ctrl | KeyModifiers.Shift));
        Assert.Equal("F3", KeyCombo.FromVirtualKey(0x72, KeyModifiers.None)!.Value.Key);
        Assert.Equal("3", KeyCombo.FromVirtualKey(0x63, KeyModifiers.Ctrl)!.Value.Key);
        Assert.Null(KeyCombo.FromVirtualKey(0x10, KeyModifiers.Shift)); // Shift alone
    }

    [Fact]
    public void WritesKeysAsWindowsDoes()
    {
        Assert.Equal("Ctrl+Shift+T", Shortcuts.Combo(ShortcutAction.ReopenClosedTab)!.Value.Text);
        Assert.Equal("Ctrl+1…9", Shortcuts.Get(ShortcutAction.SelectTab).KeysText);
        Assert.Equal("Ctrl+Alt+arrows", Shortcuts.Get(ShortcutAction.FocusPane).KeysText);
        Assert.Equal("Ctrl+Shift+] or Ctrl+Tab", Shortcuts.Get(ShortcutAction.NextTab).KeysText);
        Assert.Equal("—", Shortcuts.Get(ShortcutAction.Disconnect).KeysText);
        Assert.Equal("New tab (Ctrl+T)", Shortcuts.Help("New tab", ShortcutAction.NewTab));
    }

    [Fact]
    public void GroupsCoverTheTableInOrder()
    {
        var groups = Shortcuts.Groups.ToList();
        Assert.Equal(Enum.GetValues<ShortcutGroup>(), groups.Select(g => g.Group));
        Assert.Equal(Shortcuts.All.Count, groups.Sum(g => g.Shortcuts.Count));
    }
}

public class ShellCommandsTests
{
    [Fact]
    public void TheNewestHandlerThatCanRunWins()
    {
        var commands = new ShellCommands();
        var log = new List<string>();
        commands.Register(ShortcutAction.Find, () => log.Add("general"));
        var showing = true;
        var registration = commands.Register(ShortcutAction.Find, () => log.Add("terminal"), () => showing);
        Assert.True(commands.Perform(ShortcutAction.Find));
        showing = false;
        Assert.True(commands.Perform(ShortcutAction.Find));
        showing = true;
        registration.Dispose();
        Assert.True(commands.Perform(ShortcutAction.Find));
        Assert.Equal(["terminal", "general", "general"], log);
        Assert.False(commands.Perform(ShortcutAction.Broadcast));
    }

    [Fact]
    public void HandlesKeysWithTheirIndex()
    {
        var commands = new ShellCommands();
        var picked = -1;
        var performed = 0;
        commands.Performed += _ => performed++;
        commands.Register(ShortcutAction.SelectTab, i => picked = i);
        Assert.True(commands.TryHandle(new KeyCombo("4"), inTerminal: true));
        Assert.Equal(3, picked);
        Assert.False(commands.TryHandle(new KeyCombo("Q"), inTerminal: true));
        Assert.Equal(1, performed);
    }
}
