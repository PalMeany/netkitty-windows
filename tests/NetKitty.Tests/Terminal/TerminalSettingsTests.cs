using NetKitty.Core.Ffi;
using NetKitty.Logic.Terminal;
using Xunit;

namespace NetKitty.Tests.Terminal;

public class TerminalSettingsTests : IDisposable
{
    readonly string dir = Directory.CreateTempSubdirectory("nk-settings-").FullName;
    public void Dispose() => Directory.Delete(dir, true);

    [Fact]
    public void DefaultsMatchTheMac()
    {
        var settings = new TerminalSettings(new MemoryPreferenceStore());
        Assert.Equal(14, settings.FontSize);
        Assert.Equal(TerminalTheme.SystemId, settings.ThemeId);
        Assert.True(settings.AltIsMeta);
        Assert.Equal(10_000, settings.Scrollback);
        Assert.Equal(CursorShape.Block, settings.CursorShape);
        Assert.Equal(BellMode.Sound, settings.Bell);
        Assert.True(settings.AutoReconnect);
        Assert.Equal("xterm-256color", settings.TerminalType);
        Assert.Equal(RightClickAction.CopyOrPaste, settings.RightClick);
    }

    [Fact]
    public void ChangesSurviveARestart()
    {
        var path = Path.Combine(dir, "preferences.json");
        var settings = new TerminalSettings(new JsonPreferenceStore(path))
        {
            FontSize = 18, ThemeId = "dracula", CursorShape = CursorShape.Bar, Bell = BellMode.Visual,
            TerminalType = "vt220", Scrollback = 50_000, FontName = "Consolas",
        };
        settings.IncreaseFont();
        var again = new TerminalSettings(new JsonPreferenceStore(path));
        Assert.Equal(19, again.FontSize);
        Assert.Equal("dracula", again.ThemeId);
        Assert.Equal(CursorShape.Bar, again.CursorShape);
        Assert.Equal(BellMode.Visual, again.Bell);
        Assert.Equal("vt220", again.TerminalType);
        Assert.Equal(50_000, again.Scrollback);
        Assert.Equal("'Consolas', " + TerminalSettings.DefaultFontStack, again.FontFamilyCss());
    }

    [Fact]
    public void ADamagedFileCostsOnlyTheSettings()
    {
        var path = Path.Combine(dir, "preferences.json");
        File.WriteAllText(path, "{ not json");
        var settings = new TerminalSettings(new JsonPreferenceStore(path));
        Assert.Equal(14, settings.FontSize);
    }

    [Fact]
    public void PageOptionsSpeakTheTerminalPagesNames()
    {
        var settings = new TerminalSettings(new MemoryPreferenceStore())
        {
            CursorShape = CursorShape.Underline, Bell = BellMode.Visual,
        };
        var options = settings.PageOptions(TerminalTheme.Named("nord")!);
        Assert.Equal("underline", options["cursorStyle"]);
        Assert.Equal("visual", options["bell"]);
        var keys = (IReadOnlyList<string>)options["appKeys"];
        Assert.Contains("Ctrl+Shift+C", keys);
        Assert.Contains("Ctrl+Shift+V", keys);
        Assert.Contains("Ctrl+Alt+Left", keys);
        Assert.DoesNotContain("Ctrl+C", keys);
        Assert.DoesNotContain("Ctrl+D", keys);
        Assert.DoesNotContain("Ctrl+N", keys); // the shell's next-history
        Assert.Equal("copyorpaste", options["rightClick"]);
        Assert.Equal("#2e3440", ((IReadOnlyDictionary<string, string>)options["theme"])["background"]);
    }

    [Fact]
    public void AnUnknownTypeFallsBack()
    {
        var store = new MemoryPreferenceStore();
        store.Set(TerminalSettings.Keys.TerminalType, "xterm-ghost");
        store.Set(TerminalSettings.Keys.Theme, "dark");
        var settings = new TerminalSettings(store);
        Assert.Equal("xterm-256color", settings.TerminalType);
        Assert.Equal("netkitty-dark", settings.ThemeId);
    }

    [Fact]
    public void FontSizeStaysInRange()
    {
        var settings = new TerminalSettings(new MemoryPreferenceStore()) { FontSize = 36 };
        settings.IncreaseFont();
        Assert.Equal(36, settings.FontSize);
        settings.FontSize = 8;
        settings.DecreaseFont();
        Assert.Equal(8, settings.FontSize);
    }

    [Fact]
    public void ThemesComeFromTheSharedCatalog()
    {
        Assert.Equal(25, TerminalTheme.Catalog.Count);
        Assert.All(TerminalTheme.Catalog, theme => Assert.Equal(16, theme.Ansi.Length));
        Assert.Equal("netkitty-dark", TerminalTheme.System(dark: true).Id);
        Assert.Equal("netkitty-light", TerminalTheme.System(dark: false).Id);
        var settings = new TerminalSettings(new MemoryPreferenceStore());
        Assert.Equal("netkitty-light", settings.Theme(darkAppearance: false).Id);
        Assert.Equal("nord", settings.Theme(false, "nord").Id);
        Assert.Equal("netkitty-dark", settings.Theme(true, "gone").Id);
        var xterm = TerminalTheme.Named("netkitty-dark")!.XtermTheme();
        Assert.Equal("#151728", xterm["background"]);
        Assert.Equal("#ffffff", xterm["brightWhite"]);
    }

    [Fact]
    public void ServerTextLosesWhatCouldSpoofIt()
    {
        Assert.Equal("a b", UntrustedText.SingleLine("a\u001b\nb", 20));
        Assert.Equal("evil⟦U+202E⟧txt", UntrustedText.Visible("evil‮txt"));
        Assert.Equal("می‌خواهم", UntrustedText.Cleaned("می‌خواهم"));
        Assert.Equal("abc", UntrustedText.Cleaned("abcdef", 3));
    }

    [Fact]
    public void AuthFailuresSayWhatWasTried()
    {
        Assert.Equal("The server rejected the password. It would also accept SSH key.",
            CoreErrorText.AuthFailureMessage([SshAuthKind.Password], [SshAuthKind.Password, SshAuthKind.PublicKey], false));
        Assert.Equal("The server offered no sign-in method that NetKitty supports.",
            CoreErrorText.AuthFailureMessage([], [], false));
        Assert.True(new CoreException.Cancelled().IsUserChoice());
        Assert.False(new CoreException.HostKeyRejected().IsUserChoice());
        Assert.Equal("Jump host 2 (bastion:2222) failed: refused.",
            new CoreException.JumpHostFailed(1, "bastion", 2222, "refused").DisplayMessage());
    }
}
