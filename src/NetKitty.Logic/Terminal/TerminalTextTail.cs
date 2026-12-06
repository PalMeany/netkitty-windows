using System.Text;

namespace NetKitty.Logic.Terminal;

/// The last lines a pane printed, as plain text: for "Include last output" in Ask AI and for
/// autocomplete. Escape sequences are dropped, and carriage returns and backspaces edit the
/// line, as with session logs in plain text.
public sealed class TerminalTextTail
{
    public const int DefaultLines = 200;

    readonly int limit;
    readonly AnsiStripper stripper = new();
    readonly LinkedList<string> lines = new();
    readonly List<byte> partial = [];
    readonly object gate = new();

    public TerminalTextTail(int limit = DefaultLines) => this.limit = Math.Max(1, limit);

    public void Append(ReadOnlySpan<byte> output)
    {
        var plain = stripper.Feed(output);
        lock (gate)
        {
            foreach (var b in plain)
            {
                if (b == (byte)'\n')
                {
                    lines.AddLast(Encoding.UTF8.GetString(partial.ToArray()));
                    partial.Clear();
                    if (lines.Count > limit) lines.RemoveFirst();
                }
                else partial.Add(b);
            }
        }
    }

    /// The last `count` lines, oldest first, the unfinished one included when it has text.
    public IReadOnlyList<string> LastLines(int count)
    {
        lock (gate)
        {
            var all = lines.ToList();
            var pending = stripper.Pending();
            var current = Encoding.UTF8.GetString(partial.Concat(pending).ToArray());
            if (current.Length > 0) all.Add(current);
            return all.Skip(Math.Max(0, all.Count - count)).ToList();
        }
    }

    public void Clear()
    {
        lock (gate)
        {
            lines.Clear();
            partial.Clear();
        }
    }
}
