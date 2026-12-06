using System.Text;
using System.Text.RegularExpressions;
using Xunit;

namespace NetKitty.Tests.Platform;

/// The live scripts run on the owner's gaming PC. These checks keep anything that could
/// take focus, show a window or send input out of them, and the hidden, minimized,
/// no-activate start in. The one exception is NkLiveNormal.psm1, the visible mode the owner
/// allows explicitly: it is checked for its own guards instead.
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
        // The PC checks out with core.autocrlf: compare with \n line ends everywhere.
        var text = File.ReadAllText(Path.Combine(LiveDir, file)).Replace("\r\n", "\n");
        text = Regex.Replace(text, "<#.*?#>", "", RegexOptions.Singleline);
        return string.Join('\n', text.Split('\n').Where(l =>
        {
            var t = l.TrimStart();
            return !t.StartsWith('#') && !t.StartsWith("//");
        }));
    }

    /// The visible mode, allowed only with the owner's permission.
    const string NormalModule = "NkLiveNormal.psm1";

    public static IEnumerable<object[]> Scripts() =>
        Directory.GetFiles(LiveDir).Where(f => f.EndsWith(".ps1") || f.EndsWith(".psm1"))
            .Where(f => Path.GetFileName(f) != NormalModule)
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
        foreach (var file in new[] { "NkLive.psm1", NormalModule })
        {
            var bytes = File.ReadAllBytes(Path.Combine(LiveDir, file));
            Assert.True(bytes.AsSpan().StartsWith(Encoding.UTF8.Preamble), $"{file} needs a UTF-8 BOM");
        }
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

    [Fact]
    public void NormalModeIsExplicitAndOnlyItsModuleShowsOrTypes()
    {
        var module = Code(NormalModule);
        // It refuses to load without NK_LIVE_NORMAL=1, before anything else.
        var gate = module.IndexOf("if ($env:NK_LIVE_NORMAL -ne '1')", StringComparison.Ordinal);
        Assert.True(gate >= 0, "NkLiveNormal.psm1 must refuse without NK_LIVE_NORMAL=1");
        Assert.True(gate < module.IndexOf("Add-Type", StringComparison.Ordinal));
        Assert.Contains("throw 'NkLiveNormal needs NK_LIVE_NORMAL=1", module);

        // Only run-interactive.ps1 sets it, and only with -Normal; run-live.sh passes -Normal
        // only with NK_LIVE_NORMAL=1.
        var runner = Code("run-interactive.ps1");
        Assert.Contains("[switch]$Normal", runner);
        Assert.Contains("$normalEnv = if ($Normal) { \"`$env:NK_LIVE_NORMAL = '1'\" }", runner);
        Assert.Contains("[ \"${NK_LIVE_NORMAL:-}\" = 1 ] && EXTRA=\"$EXTRA -Normal\"", Code("run-live.sh"));
        foreach (var file in Scripts().Select(s => (string)s[0]))
        {
            var code = Code(file);
            Assert.False(code.Contains("NkLiveNormal", StringComparison.Ordinal) && file is "NkLive.psm1",
                "NkLive.psm1 must not pull in the visible mode");
            if (file != "run-interactive.ps1")
                Assert.DoesNotContain("NK_LIVE_NORMAL = '1'", code);
        }
        // Even in normal mode the hidden runner's own processes must never take the foreground.
        Assert.Contains("$oursPattern = if ($Normal) { 'powershell|conhost|wscript' } else { 'NetKitty|powershell|conhost|wscript' }", runner);
        // The minimized start does not change.
        Assert.Contains("$env:NETKITTY_LIVE_MINIMIZED = '1'", Code("NkLive.psm1"));
        Assert.Contains("Remove-Item Env:\\NETKITTY_LIVE_MINIMIZED", module);
    }

    [Fact]
    public void NormalModeTypesOnlyWhileNetKittyIsInFront()
    {
        var module = Code(NormalModule);
        // One SendInput declaration and one call, in Send, right after the checks.
        Assert.Equal(2, Regex.Matches(module, @"\bSendInput\(").Count);
        var send = Regex.Match(module, @"static bool Send\(List<INPUT> inputs\) \{(.*?)\n    \}", RegexOptions.Singleline);
        Assert.True(send.Success, "the single Send method is gone");
        var body = send.Groups[1].Value;
        var check = body.IndexOf("if (!OursInFront()) return false;", StringComparison.Ordinal);
        var game = body.IndexOf("if (GameReason != null) return false;", StringComparison.Ordinal);
        var call = body.IndexOf("SendInput(", StringComparison.Ordinal);
        var owner = body.IndexOf("if (OwnerReason != null || OwnerActive()) return false;", StringComparison.Ordinal);
        Assert.True(check >= 0 && game >= 0 && owner >= 0 && call > check && call > game && call > owner,
            "Send must check the foreground, a game and the owner first");
        // OursInFront is the foreground window belonging to the process this run started.
        Assert.Contains("public static bool OursInFront() { return IsOurs(GetForegroundWindow()); }", module);
        Assert.Contains("return pid == (uint)OurPid;", module);
        // The PowerShell side checks too, before every chord, text and focus move; when Windows
        // refuses the foreground the step is skipped, never forced.
        Assert.Equal(3, Regex.Matches(module, @"    Assert-NkInFront ").Count);
        Assert.Contains("throw \"NOFOCUS: not $What`: NetKitty is not the foreground window\"", module);
        Assert.Contains("$script:NeedsRunWithoutOwner = 'нужен прогон без владельца'", module);
        Assert.Single(Regex.Matches(module, @"\.SetFocus\(\)"));
        // Window size changes only for the NetKitty window this run started.
        Assert.Contains("if ($w.Current.ProcessId -ne [NkLive.Normal]::OurPid) { throw 'not our window' }", module);
        // No mouse input.
        Assert.DoesNotContain("mouse_event", module);
        Assert.DoesNotContain("INPUT_MOUSE", module);
    }

    [Fact]
    public void NormalModeTouchesOnlyItsOwnWindowsAndStopsForAGame()
    {
        var module = Code(NormalModule);
        // SetForegroundWindow: one declaration, one call, on a window of ours.
        Assert.Equal(2, Regex.Matches(module, @"\bSetForegroundWindow\(").Count);
        var bring = Regex.Match(module, @"public static bool BringOurs\(IntPtr hwnd\) \{(.*?)\n    \}", RegexOptions.Singleline).Groups[1].Value;
        Assert.True(bring.IndexOf("if (!IsOurs(hwnd)) return false;", StringComparison.Ordinal) is >= 0 and var i
            && i < bring.IndexOf("SetForegroundWindow(", StringComparison.Ordinal));
        // ShowWindow only minimizes, and only our windows.
        foreach (Match m in Regex.Matches(module, @"ShowWindow\(([^)]*)\)"))
            Assert.True(m.Groups[1].Value.Contains("SW_MINIMIZE") || m.Groups[1].Value.Contains("int cmd"), m.Value);
        Assert.Contains("if (IsOurs(h) && !IsIconic(h)) { ShowWindow(h, SW_MINIMIZE); n++; }", module);
        foreach (var bad in new[] { "SW_RESTORE", "SW_SHOWNORMAL", "BringWindowToTop", "SwitchToThisWindow", "AttachThreadInput",
                     "SendMessage", "PostMessage", "SetWindowPos", "MoveWindow", "Start-Process" })
            Assert.DoesNotContain(bad, module);
        // The game watch: the known games and anti-cheat, and a fullscreen window not ours.
        foreach (var game in new[] { "faceit", "cs2", "aces", "dota2", "valorant" })
            Assert.Contains(game, module);
        Assert.Contains("if (fg != IntPtr.Zero && !IsOurs(fg) && Fullscreen(fg))", module);
        Assert.Contains("GameReason = why;\n        MinimizeOurs();", module);
        // Every step checks first, and a game stops the run with exit 6.
        Assert.Contains("function Invoke-NkStep([Parameter(Mandatory)] [string]$Name, [Parameter(Mandatory)] [scriptblock]$Body) {\n    Assert-NkNoGame", module);
        Assert.Contains("`$code = 6", Code("run-interactive.ps1"));
    }

    [Fact]
    public void NormalModeWaitsForTheOwnerToBeAwayAndStopsWhenHeIsBack()
    {
        var module = Code(NormalModule);
        // Only the time of the last input is read: no hooks, no key state.
        Assert.Contains("GetLastInputInfo(ref LASTINPUTINFO info)", module);
        foreach (var bad in new[] { "SetWindowsHookEx", "GetAsyncKeyState", "GetKeyState", "GetKeyboardState", "RegisterRawInput" })
            Assert.DoesNotContain(bad, module);
        // It starts only after the PC has been idle, and watches from then on.
        var start = Regex.Match(module, @"function Start-NetKittyNormal \{(.*?)\n\}", RegexOptions.Singleline).Groups[1].Value;
        var idle = start.IndexOf("Wait-NkOwnerIdle", StringComparison.Ordinal);
        var watch = start.IndexOf("[NkLive.Normal]::WatchOwnerFromNow()", StringComparison.Ordinal);
        var launch = start.IndexOf("LaunchMaximized", StringComparison.Ordinal);
        Assert.True(idle >= 0 && watch > idle && launch > watch, "wait for idle, watch, then launch");
        // Idle with a fullscreen window in front (a video, a game) is not free: it waits.
        Assert.Contains("while ([NkLive.Normal]::IdleMs() -lt $Seconds * 1000 -or [NkLive.Normal]::CheckGame())", module);
        Assert.True(start.IndexOf("Assert-NkNoGame", idle, StringComparison.Ordinal) is var again && again > idle && again < launch,
            "check for a game again right before the launch");
        // The owner's input minimizes our windows and stops the run with exit 7.
        // His input while NetKitty is in front: minimize ours, stop. Behind his app: carry on.
        Assert.Contains("if (OursInFront()) {\n                OwnerReason = \"input from the owner (\" + Describe() + \")\";\n                MinimizeOurs();", module);
        // No foreground request while he is using the PC.
        Assert.Contains("if ([NkLive.Normal]::IdleMs() -lt 10000) { throw \"NOFOCUS:", module);
        Assert.Contains("if ([NkLive.Normal]::OwnerReason) { throw \"OWNER:", module);
        Assert.Contains("`$code = 7", Code("run-interactive.ps1"));
    }

    [Fact]
    public void OurUiAutomationActionsAreNotTakenForTheOwner()
    {
        // A UIA Invoke registers as input (measured on the PC: idle 220 s -> 16 ms). Every
        // pattern call goes through Use-NkUia, which marks it as ours.
        var live = Code("NkLive.psm1");
        Assert.Contains("[NkLive.Native]::BeginAction()\n    try { & $Action } finally { [NkLive.Native]::EndAction() }", live);
        var calls = new Regex(@"\.(Invoke|Toggle|Select|Expand|SetFocus)\(\)|\.SetValue\(|\.Resize\(|SetWindowVisualState\(");
        foreach (var file in Directory.GetFiles(LiveDir).Where(f => f.EndsWith(".ps1") || f.EndsWith(".psm1")))
            foreach (var line in Code(Path.GetFileName(file)).Split('\n'))
                if (calls.IsMatch(line) && !line.Contains("Use-NkUia {") && !line.Contains("static extern"))
                    Assert.Fail($"{Path.GetFileName(file)}: a UIA action outside Use-NkUia: {line.Trim()}");
        // The owner watch leaves out input during our actions and for 1.5 s after.
        var module = Code(NormalModule);
        Assert.Contains("if (watchFrom == 0 || sending || OursRecently()) return false;", module);
        Assert.Contains("return ours != 0 && unchecked((int)(LastInput() - ours)) < 1500;", module);
    }
}
