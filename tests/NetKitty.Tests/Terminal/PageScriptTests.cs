using System.Diagnostics;
using Xunit;

namespace NetKitty.Tests.Terminal;

/// Runs the terminal page's own tests (Terminal/js, `node --test`) when node is installed.
/// Without node it passes: the page is then only checked on Windows, by hand.
public class PageScriptTests
{
    static string? FindNode()
    {
        if (Environment.GetEnvironmentVariable("NODE") is { Length: > 0 } set && File.Exists(set)) return set;
        var names = OperatingSystem.IsWindows() ? new[] { "node.exe" } : ["node"];
        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator))
        {
            foreach (var name in names)
            {
                var candidate = Path.Combine(dir, name);
                if (File.Exists(candidate)) return candidate;
            }
        }
        var nvm = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".nvm", "versions", "node");
        return Directory.Exists(nvm)
            ? Directory.GetDirectories(nvm).OrderDescending().Select(d => Path.Combine(d, "bin", "node")).FirstOrDefault(File.Exists)
            : null;
    }

    static string Root([System.Runtime.CompilerServices.CallerFilePath] string here = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "..", "..", ".."));

    [Fact]
    public void ThePageTestsPass()
    {
        var node = FindNode();
        if (node is null) return;
        var script = Path.Combine(Root(), "tests", "NetKitty.Tests", "Terminal", "js", "terminal-page.test.js");
        var start = new ProcessStartInfo(node, ["--test", script])
        {
            RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false,
        };
        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync();
        var errors = process.StandardError.ReadToEndAsync();
        Assert.True(process.WaitForExit(60_000), "node --test timed out");
        Assert.True(process.ExitCode == 0, output.Result + errors.Result);
    }

    [Fact]
    public void ThePageLoadsOnlyBundledFiles()
    {
        var assets = Path.Combine(Root(), "src", "NetKitty.App", "Assets", "Terminal");
        var html = File.ReadAllText(Path.Combine(assets, "index.html"));
        foreach (var file in new[] { "vendor/xterm.js", "vendor/addon-fit.js", "vendor/addon-search.js",
                     "vendor/addon-unicode11.js", "vendor/addon-webgl.js", "vendor/xterm.css", "terminal-core.js", "terminal.js" })
        {
            Assert.Contains(file, html);
            Assert.True(File.Exists(Path.Combine(assets, file.Replace('/', Path.DirectorySeparatorChar))), file);
        }
        Assert.DoesNotContain("http://", html);
        Assert.Contains("default-src 'none'", html);
    }
}
