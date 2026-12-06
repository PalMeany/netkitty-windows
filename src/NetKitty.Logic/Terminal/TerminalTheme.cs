namespace NetKitty.Logic.Terminal;

/// A terminal colour theme, from the shared catalog (`TerminalThemes.Catalog.cs`). Colours
/// are 0xRRGGBB.
public sealed partial record TerminalTheme(
    string Id, string Name, bool IsDark, uint Foreground, uint Background, uint Cursor, uint Selection,
    uint Accent, uint[] Ansi)
{
    /// Follows the system appearance: NetKitty Dark or NetKitty Light.
    public const string SystemId = "system";
    public const string DefaultDarkId = "netkitty-dark";
    public const string DefaultLightId = "netkitty-light";

    /// IDs the first builds saved, before the shared catalog.
    public static readonly IReadOnlyDictionary<string, string> LegacyIds =
        new Dictionary<string, string> { ["dark"] = DefaultDarkId, ["light"] = DefaultLightId };

    public static TerminalTheme? Named(string? id)
    {
        if (id is null) return null;
        var resolved = LegacyIds.TryGetValue(id, out var mapped) ? mapped : id;
        return Catalog.FirstOrDefault(theme => theme.Id == resolved);
    }

    public static TerminalTheme System(bool dark) => Named(dark ? DefaultDarkId : DefaultLightId) ?? Catalog[0];

    public static string Hex(uint color) => $"#{color & 0xFFFFFF:x6}";

    /// What the terminal page takes: xterm.js's `ITheme`, as plain names to CSS colours.
    public IReadOnlyDictionary<string, string> XtermTheme()
    {
        string[] names =
        [
            "black", "red", "green", "yellow", "blue", "magenta", "cyan", "white",
            "brightBlack", "brightRed", "brightGreen", "brightYellow", "brightBlue", "brightMagenta",
            "brightCyan", "brightWhite",
        ];
        var theme = new Dictionary<string, string>
        {
            ["foreground"] = Hex(Foreground),
            ["background"] = Hex(Background),
            ["cursor"] = Hex(Cursor),
            ["cursorAccent"] = Hex(Background),
            ["selectionBackground"] = Hex(Selection),
        };
        for (var i = 0; i < names.Length && i < Ansi.Length; i++) theme[names[i]] = Hex(Ansi[i]);
        return theme;
    }

    public bool Equals(TerminalTheme? other) => other is not null && other.Id == Id;
    public override int GetHashCode() => Id.GetHashCode();
}
