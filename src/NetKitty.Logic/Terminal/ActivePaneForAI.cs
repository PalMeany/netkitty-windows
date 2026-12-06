using NetKitty.Logic.AI;

namespace NetKitty.Logic.Terminal;

/// Ask AI's view of the terminal: the active tab's focused pane.
public sealed class ActivePaneForAI(TerminalHub hub) : IAskAITerminal
{
    /// The host's system is not known on Windows yet (the Mac guesses it from the host's
    /// tags and banner); the prompts then speak of a generic Unix shell.
    public string? HostOS => null;

    public IReadOnlyList<string> LastLines(int count) => hub.ActivePane?.Tail.LastLines(count) ?? [];

    public bool CanSend => hub.ActiveTab?.CanSend == true;

    public void Send(string text, bool run) => hub.Send(text, run);
}
