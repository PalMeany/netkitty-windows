using System.Text.RegularExpressions;
using NetKitty.Logic.Terminal;

namespace NetKitty.Logic.AI;

/// An AI suggestion for autocomplete: `Text` is the whole line the row shows, `Insertion`
/// what accepting it types after the cursor. Autocomplete shows it with the AI source.
public sealed record AISuggestion(string Text, string Insertion);

/// What NetKitty asks the model, and how it reads the answers.
public static partial class AIPrompts
{
    /// The system the command is for, in words. `os` is a `HostOS` raw value: `generic`,
    /// `macos`, `windows`, `freebsd`, or a Linux distribution's name.
    public static string SystemName(string? os) => os switch
    {
        null or "generic" => "Linux or another Unix-like system",
        "macos" => "macOS",
        "windows" => "Windows (OpenSSH, so the shell may be PowerShell or cmd)",
        "freebsd" => "FreeBSD",
        _ => $"Linux ({os})",
    };

    public static IReadOnlyList<ChatMessage> Command(string request, string? os, string? lastOutput)
    {
        var user = request.Trim();
        if (!string.IsNullOrEmpty(lastOutput))
            user += $"\n\nThe last lines in the terminal:\n```\n{lastOutput}\n```";
        return
        [
            ChatMessage.System(
                $"You turn a request into a shell command for {SystemName(os)}. Reply with the command only: "
                + "no explanation, no Markdown, no code fences. Use one line when you can. Do not add "
                + "destructive options the request did not ask for."),
            ChatMessage.User(user),
        ];
    }

    public static IReadOnlyList<ChatMessage> Snippet(string description, string? os) =>
    [
        ChatMessage.System(
            $"You write a short shell script for a saved snippet, for {SystemName(os)}. Reply with the script "
            + "only: no explanation, no Markdown, no code fences. Keep it short and portable."),
        ChatMessage.User(description.Trim()),
    ];

    /// Finish the line being typed. The reply is the whole line.
    public static IReadOnlyList<ChatMessage> Completion(string line, string? os) =>
    [
        ChatMessage.System(
            $"You complete a shell command being typed on {SystemName(os)}. Reply with the whole command "
            + "line on one line, starting with exactly the text given, and nothing else. If there is no "
            + "useful completion, reply with the text given unchanged."),
        ChatMessage.User(line),
    ];

    public static readonly IReadOnlyList<ChatMessage> Test = [ChatMessage.System("Reply with the word OK."), ChatMessage.User("OK?")];

    /// The command out of a reply: code fences, a `$ ` prompt and stray quotes go.
    public static string CleanCommand(string reply)
    {
        var text = reply.Trim();
        var open = text.IndexOf("```", StringComparison.Ordinal);
        if (open >= 0)
        {
            var inner = text[(open + 3)..];
            var close = inner.IndexOf("```", StringComparison.Ordinal);
            if (close >= 0) inner = inner[..close];
            // The language tag on the opening line.
            var newline = inner.IndexOf('\n');
            if (newline >= 0 && !inner[..newline].Contains(' ') && newline < 16) inner = inner[(newline + 1)..];
            text = inner.Trim();
        }
        if (text.Length > 2 && text.StartsWith('`') && text.EndsWith('`') && !text[1..^1].Contains('`'))
            text = text[1..^1];
        var lines = text.Split('\n').Select(line => line.StartsWith("$ ", StringComparison.Ordinal) ? line[2..] : line);
        return UntrustedText.Cleaned(string.Join("\n", lines), 4000).Trim();
    }

    /// A model's completion of `input` as a suggestion, if it really goes on from what was
    /// typed: one line, no control characters, and longer.
    public static AISuggestion? Suggestion(string input, string completion)
    {
        var line = CleanCommand(completion);
        if (line.Contains('\n') || line.Length <= input.Length || !line.StartsWith(input, StringComparison.Ordinal)
            || !IsShellCommand(line))
            return null;
        return new AISuggestion(line, line[input.Length..]);
    }

    /// As `ShellHistory.clean` on the Mac: what could go back to a shell. Control characters
    /// other than line breaks and tabs could drive the terminal.
    static bool IsShellCommand(string text)
    {
        var trimmed = text.Trim();
        if (trimmed.Length == 0 || trimmed.Length > 4096) return false;
        foreach (var c in trimmed)
        {
            if (c is '\n' or '\t') continue;
            if (c < 0x20 || (c >= 0x7F && c <= 0x9F) || c == '�') return false;
        }
        return true;
    }

    [GeneratedRegex(@"\s+$")]
    private static partial Regex TrailingSpace();

    /// The end of the terminal's text, for "Include last output": at most this many lines
    /// and characters, with blank lines at the end left off.
    public static string LastOutput(IEnumerable<string> lines, int maxLines = 40, int maxCharacters = 4000)
    {
        var trimmed = lines.Select(line => TrailingSpace().Replace(line, "")).ToList();
        while (trimmed.Count > 0 && trimmed[^1].Length == 0) trimmed.RemoveAt(trimmed.Count - 1);
        var text = string.Join("\n", trimmed.Skip(Math.Max(0, trimmed.Count - maxLines)));
        if (text.Length > maxCharacters)
        {
            text = text[^maxCharacters..];
            if (char.IsLowSurrogate(text[0])) text = text[1..];
        }
        return UntrustedText.Cleaned(text, maxCharacters);
    }
}
