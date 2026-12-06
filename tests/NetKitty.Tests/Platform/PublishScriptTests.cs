using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;
using NetKitty.Logic.Updates;
using Xunit;

namespace NetKitty.Tests.Platform;

/// scripts/publish-windows.sh signs and uploads releases. These checks keep it agreeing with
/// the app, and keep the signing key out of its output and out of git.
public class PublishScriptTests
{
    static string Root()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "NetKitty.sln"))) return dir.FullName;
        throw new InvalidOperationException("no NetKitty.sln above the test output");
    }

    static readonly string Script = Path.Combine(Root(), "scripts", "publish-windows.sh");

    /// The script finds the pinned keys with this pattern; it must find exactly the app's.
    [Fact]
    public void TheScriptReadsTheKeysTheAppPins()
    {
        var source = File.ReadAllText(Path.Combine(Root(), "src", "NetKitty.Logic", "Updates", "UpdateChannel.cs"));
        Assert.Contains("grep -Eo '\"[A-Za-z0-9+/]{43}=\"'", File.ReadAllText(Script));
        var found = Regex.Matches(source, "\"[A-Za-z0-9+/]{43}=\"").Select(m => m.Value.Trim('"'));
        Assert.Equal(UpdateChannel.PublicKeys, found);
    }

    /// The key goes to openssl and to file checks only: never to echo, cat, a log or a copy.
    [Fact]
    public void TheKeyIsOnlyEverGivenToOpenssl()
    {
        var lines = File.ReadAllLines(Script)
            .Where(l => !l.TrimStart().StartsWith('#') && l.Contains("\"$KEY\""));
        Assert.NotEmpty(lines);
        Assert.All(lines, line => Assert.Matches(@"(pkey -in ""\$KEY"" -pubout|-sign -inkey ""\$KEY""|stat -[fc] '%[A-Za-z]+' ""\$KEY""|\[ -f ""\$KEY"" \])", line));
    }

    [Fact]
    public void TheKeyIsIgnoredByGit()
    {
        var ignored = File.ReadAllLines(Path.Combine(Root(), ".gitignore"));
        Assert.Contains(".update-key", ignored);
    }

    /// The vpk that packs and the Velopack the app runs are one version.
    [Fact]
    public void VpkAndTheVelopackLibraryAgree()
    {
        using var tools = JsonDocument.Parse(File.ReadAllText(Path.Combine(Root(), ".config", "dotnet-tools.json")));
        var vpk = tools.RootElement.GetProperty("tools").GetProperty("vpk").GetProperty("version").GetString();
        var logic = File.ReadAllText(Path.Combine(Root(), "src", "NetKitty.Logic", "NetKitty.Logic.csproj"));
        Assert.Contains($"<PackageReference Include=\"Velopack\" Version=\"{vpk}\" />", logic);
        Assert.Contains($"--packId $PackId", File.ReadAllText(Path.Combine(Root(), "scripts", "package.ps1")));
        Assert.Contains($"$PackId = '{UpdateChannel.PackageId}'", File.ReadAllText(Path.Combine(Root(), "scripts", "package.ps1")));
    }

    [Theory]
    [InlineData("")]
    [InlineData("1.0")]
    [InlineData("v1.0.1")]
    [InlineData("1.0.1; rm -rf /")]
    public void ABadVersionIsRefusedBeforeAnythingHappens(string version)
    {
        if (OperatingSystem.IsWindows()) return;
        var start = new ProcessStartInfo("bash") { RedirectStandardError = true, RedirectStandardOutput = true };
        start.ArgumentList.Add(Script);
        start.ArgumentList.Add(version);
        // Points everything somewhere harmless, in case the check ever moved.
        start.Environment["NETKITTY_PC"] = "nobody@127.0.0.1";
        start.Environment["NETKITTY_SERVER"] = "nobody@127.0.0.1";
        start.Environment["NETKITTY_UPDATE_KEY"] = "/nonexistent";
        using var process = Process.Start(start)!;
        var error = process.StandardError.ReadToEnd();
        process.WaitForExit();
        Assert.NotEqual(0, process.ExitCode);
        Assert.Contains("usage:", error);
    }
}
