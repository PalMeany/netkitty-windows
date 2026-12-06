using System.Text;
using System.Text.RegularExpressions;
using Xunit;

namespace NetKitty.Tests.Platform;

/// The live scripts run on the owner's gaming PC. These checks keep anything that could
/// take focus, show a window or send input out of them, and the hidden, minimized,
/// no-activate start in.
public class LiveScriptsTests
{
    static readonly string LiveDir = Path.Combine(RepoRoot(), "scripts", "live");

    static string RepoRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "NetKitty.sln"))) return dir.FullName;
        throw new InvalidOperationException("no NetKitty.sln above the test output");
    }

    /// The script without comments: <# … #> blocks and lines starting with # or //.
    static string Code(string file)
    {
        var text = File.ReadAllText(Path.Combine(LiveDir, file));
        text = Regex.Replace(text, "<#.*?#>", "", RegexOptions.Singleline);
        return string.Join('\n', text.Split('\n').Where(l =>
        {
            var t = l.TrimStart();
            return !t.StartsWith('#') && !t.StartsWith("//");
        }));
    }

    public static IEnumerable<object[]> Scripts() =>
        Directory.GetFiles(LiveDir).Where(f => f.EndsWith(".ps1") || f.EndsWith(".psm1"))
            .Select(f => new object[] { Path.GetFileName(f) });

    static readonly string[] Forbidden =
    [
        "SetForegroundWindow", "AllowSetForegroundWindow", "BringWindowToTop", "SwitchToThisWindow",
        "SetFocus", "SetActiveWindow", ".Activate(", "SW_RESTORE", "SW_SHOWNORMAL", "SW_MAXIMIZE",
        "SW_SHOW ", "SendKeys", "SendInput", "keybd_event", "mouse_event", "SendMessage", "PostMessage",
        "Start-Process", "-WindowStyle", "Process]::Start", "Diagnostics.Process.Start",
        "CopyFromScreen", "GetDesktopWindow",
    ];

    [Theory]
    [MemberData(nameof(Scripts))]
    public void NothingTakesFocusShowsAWindowOrSendsInput(string file)
    {
        var code = Code(file);
        foreach (var bad in Forbidden)
            Assert.False(code.Contains(bad, StringComparison.OrdinalIgnoreCase), $"{file} uses {bad}");
        // The only ShowWindow call minimizes without activating.
        foreach (Match m in Regex.Matches(code, @"ShowWindow\w*\(([^)]*)\)"))
            Assert.True(m.Groups[1].Value.Contains("SW_SHOWMINNOACTIVE") || m.Groups[1].Value.Contains("int cmd"),
                $"{file}: {m.Value}");
    }

    [Fact]
    public void NetKittyStartsMinimizedAndNotActivated()
    {
        var code = Code("NkLive.psm1");
        Assert.Contains("STARTF_USESHOWWINDOW = 1", code);
        Assert.Contains("SW_SHOWMINNOACTIVE = 7", code);
        Assert.Contains("si.dwFlags = STARTF_USESHOWWINDOW", code);
        Assert.Contains("si.wShowWindow = SW_SHOWMINNOACTIVE", code);
        Assert.Contains("$env:NETKITTY_LIVE_MINIMIZED = '1'", code);
        Assert.Contains("LaunchMinimizedNoActivate", code);
    }

    [Fact]
    public void ScreenshotsArePrintWindowOfTheWindowAndSkipWhenBlank()
    {
        var code = Code("NkLive.psm1");
        Assert.Contains("PW_RENDERFULLCONTENT = 2", code);
        Assert.Contains("\"blank\"", code);
        Assert.Contains("нужен прогон без игры", code);
    }

    [Fact]
    public void TheModuleKeepsItsBomSoWindowsPowerShellReadsTheRussianNote()
    {
        var bytes = File.ReadAllBytes(Path.Combine(LiveDir, "NkLive.psm1"));
        Assert.True(bytes.AsSpan().StartsWith(Encoding.UTF8.Preamble), "NkLive.psm1 needs a UTF-8 BOM");
    }

    [Fact]
    public void TheDriverRunsHiddenThroughWscriptAndHeadlessConhost()
    {
        var code = Code("run-interactive.ps1");
        Assert.Contains(@"System32\wscript.exe", code);
        Assert.Contains("//B //NoLogo", code);
        Assert.Contains("--headless", code);
        Assert.Contains("\", 0, True)", code); // WScript.Shell.Run: window style 0, wait
        Assert.Contains("-LogonType Interactive", code);
        Assert.Contains("Unregister-ScheduledTask", code);
    }

    [Fact]
    public void TheForegroundIsGuardedAroundEveryRun()
    {
        var code = Code("run-interactive.ps1");
        Assert.Contains("Get-NkForeground", code);
        Assert.Contains("Start-NkForegroundWatch", code);
        Assert.Contains("Stop-NkForegroundWatch", code);
        Assert.Contains("`$code = 5", code);
    }

    [Fact]
    public void AFullscreenAppStopsTheRunUnlessAllowed()
    {
        var code = Code("run-interactive.ps1");
        Assert.Contains("$refuse = if ($AllowFullscreen) { '$false' } else { '$true' }", code);
        Assert.Contains("`$code = 4", code);
        Assert.DoesNotContain("RefuseIfFullscreen", code);
    }
}
