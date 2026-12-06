using NetKitty.Logic.AI;
using Xunit;

namespace NetKitty.Tests.AI;

public class AIPromptsTests
{
    [Fact]
    public void CommandPromptHasTheSystemAndOutputOnlyWhenGiven()
    {
        var plain = AIPrompts.Command(" free disk space ", "ubuntu", null);
        Assert.Equal(2, plain.Count);
        Assert.Contains("Linux (ubuntu)", plain[0].Content);
        Assert.Equal("system", plain[0].Role);
        Assert.Equal("free disk space", plain[1].Content);
        Assert.Equal("user", plain[1].Role);
        var withOutput = AIPrompts.Command("why", null, "E: Unable to locate package");
        Assert.Contains("E: Unable to locate package", withOutput[1].Content);
        Assert.Contains("Linux or another Unix-like system", withOutput[0].Content);
        Assert.Contains("macOS", AIPrompts.Snippet("backup", "macos")[0].Content);
        Assert.Contains("Windows", AIPrompts.Completion("dir", "windows")[0].Content);
        Assert.Equal("FreeBSD", AIPrompts.SystemName("freebsd"));
        Assert.Equal("Linux or another Unix-like system", AIPrompts.SystemName("generic"));
    }

    [Fact]
    public void CleaningCommands()
    {
        Assert.Equal("ls -la", AIPrompts.CleanCommand("```bash\nls -la\n```"));
        Assert.Equal("df -h", AIPrompts.CleanCommand("Here:\n```\ndf -h\n```\nDone"));
        Assert.Equal("uptime", AIPrompts.CleanCommand("`uptime`"));
        Assert.Equal("sudo apt update", AIPrompts.CleanCommand("$ sudo apt update"));
        Assert.Equal("echo hi[31m", AIPrompts.CleanCommand("echo hi\u001b[31m"));
        Assert.Equal("for f in *; do\n  echo $f\ndone", AIPrompts.CleanCommand("for f in *; do\n  echo $f\ndone"));
        Assert.Equal("echo a‮b".Replace("‮", ""), AIPrompts.CleanCommand("echo a‮b"));
    }

    [Fact]
    public void AISuggestionsOnlyGoOnFromWhatWasTyped()
    {
        Assert.Equal(new AISuggestion("docker ps -a --format '{{.Names}}'", " -a --format '{{.Names}}'"),
            AIPrompts.Suggestion("docker ps", "docker ps -a --format '{{.Names}}'"));
        Assert.Null(AIPrompts.Suggestion("docker ps", "docker ps"));
        Assert.Null(AIPrompts.Suggestion("docker ps", "podman ps -a")); // it would have to delete
        Assert.Null(AIPrompts.Suggestion("ls", "ls -la\nrm -rf /"));
    }

    [Fact]
    public void LastOutputIsBounded()
    {
        var lines = Enumerable.Range(1, 100).Select(i => $"line {i}   ").Concat(["", ""]);
        Assert.Equal("line 98\nline 99\nline 100", AIPrompts.LastOutput(lines, maxLines: 3));
        Assert.Equal(4000, AIPrompts.LastOutput([new string('x', 9000)]).Length);
        Assert.Equal("ok[0m", AIPrompts.LastOutput(["ok\u001b[0m"]));
    }
}
