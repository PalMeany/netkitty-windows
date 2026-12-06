using CommunityToolkit.Mvvm.ComponentModel;

namespace NetKitty.Logic.Terminal;

/// The cursor's shape. A program in the terminal may change it for a while, as vim does.
public enum CursorShape { Block, Underline, Bar }

/// What the terminal bell (BEL) does. A sound or a flash also marks a tab in the background.
public enum BellMode { None, Sound, Visual }

/// What a right click in the terminal does. Windows Terminal's default: copy a selection,
/// paste when there is none.
public enum RightClickAction { CopyOrPaste, Paste, Menu }

/// Which keys the terminal takes for the app. The Mac uses Command, which no shell sees; on
/// Windows Ctrl+W, Ctrl+B, Ctrl+D and the like are the shell's, so by default the terminal
/// takes Ctrl+Shift letters, as Windows Terminal does. `Ctrl` also takes Ctrl+F, Ctrl+W,
/// Ctrl+K, Ctrl+J, Ctrl+B, Ctrl+S, Ctrl+D and Ctrl+R, as the Mac takes Command ones.
/// Ctrl+C always stays with the shell.
public enum TerminalAppKeys { CtrlShift, Ctrl }

/// Font, colour and behaviour settings, shared by every terminal, as `TerminalSettings` on
/// the Mac. Each change is saved at once.
public sealed partial class TerminalSettings : ObservableObject
{
    public const double DefaultFontSize = 14;
    public const double MinFontSize = 8;
    public const double MaxFontSize = 36;

    /// The `TERM` values a shell can be opened with. xterm.js is xterm-compatible, so these
    /// are xterm and the older terminals it covers.
    public static readonly IReadOnlyList<string> TerminalTypes = ["xterm-256color", "xterm", "xterm-16color", "vt220", "vt100"];
    public const string DefaultTerminalType = "xterm-256color";

    /// The font the page falls back through when `FontName` is empty: what Windows ships
    /// for code, then the font bundled with the app.
    public const string DefaultFontStack = "'Cascadia Mono', Consolas, 'Source Code Pro', monospace";

    /// Bundled with the app (`Assets/Fonts`, SIL OFL), and loaded by the terminal page.
    public static readonly IReadOnlyList<string> BundledFonts = ["Source Code Pro"];

    /// What the font picker offers: the default, the bundled font, and the monospaced fonts
    /// every Windows 10 and 11 has.
    public static readonly IReadOnlyList<string> FontChoices =
        ["", "Source Code Pro", "Cascadia Mono", "Cascadia Code", "Consolas", "Lucida Console", "Courier New"];

    public static readonly IReadOnlyList<int> ScrollbackChoices = [1_000, 5_000, 10_000, 50_000, 100_000];

    public static class Keys
    {
        public const string FontName = "terminalFontName";
        public const string FontSize = "terminalFontSize";
        public const string Theme = "terminalTheme";
        public const string AltIsMeta = "terminalOptionAsMeta";
        public const string Scrollback = "terminalScrollback";
        public const string CursorShape = "terminalCursorShape";
        public const string CursorBlink = "terminalCursorBlink";
        public const string Bell = "terminalBell";
        public const string SelectToCopy = "terminalSelectToCopy";
        public const string BoldIsBright = "terminalBoldIsBright";
        public const string AutoReconnect = "terminalAutoReconnect";
        public const string TerminalType = "terminalType";
        public const string RightClick = "terminalRightClick";
        public const string AppKeys = "terminalAppKeys";
    }

    readonly IPreferenceStore store;

    [ObservableProperty] private string fontName;
    [ObservableProperty] private double fontSize;
    [ObservableProperty] private string themeId;
    /// Alt sends Esc first, as Option does on the Mac with "Use Option as Meta".
    [ObservableProperty] private bool altIsMeta;
    [ObservableProperty] private int scrollback;
    [ObservableProperty] private CursorShape cursorShape;
    [ObservableProperty] private bool cursorBlink;
    [ObservableProperty] private BellMode bell;
    /// Copies a selection when the mouse is released.
    [ObservableProperty] private bool selectToCopy;
    /// Bold text in one of the first eight colours takes its bright variant.
    [ObservableProperty] private bool boldIsBright;
    /// Opens the shell again after the connection drops, but not after the user ends it.
    [ObservableProperty] private bool autoReconnect;
    /// `TERM` for new shells. A shell that is already open keeps what it started with.
    [ObservableProperty] private string terminalType;
    [ObservableProperty] private RightClickAction rightClick;
    [ObservableProperty] private TerminalAppKeys appKeys;

    public TerminalSettings(IPreferenceStore store)
    {
        this.store = store;
        fontName = store.GetString(Keys.FontName) ?? "";
        var size = store.GetDouble(Keys.FontSize) ?? 0;
        fontSize = size > 0 ? Math.Clamp(size, MinFontSize, MaxFontSize) : DefaultFontSize;
        var stored = store.GetString(Keys.Theme) ?? TerminalTheme.SystemId;
        themeId = TerminalTheme.LegacyIds.TryGetValue(stored, out var mapped) ? mapped : stored;
        altIsMeta = store.GetBool(Keys.AltIsMeta) ?? true;
        var lines = store.GetInt(Keys.Scrollback) ?? 0;
        scrollback = lines > 0 ? (int)Math.Min(lines, 1_000_000) : 10_000;
        cursorShape = ParseEnum(store.GetString(Keys.CursorShape), CursorShape.Block);
        cursorBlink = store.GetBool(Keys.CursorBlink) ?? true;
        bell = ParseEnum(store.GetString(Keys.Bell), BellMode.Sound);
        selectToCopy = store.GetBool(Keys.SelectToCopy) ?? false;
        boldIsBright = store.GetBool(Keys.BoldIsBright) ?? false;
        autoReconnect = store.GetBool(Keys.AutoReconnect) ?? true;
        var type = store.GetString(Keys.TerminalType) ?? "";
        terminalType = TerminalTypes.Contains(type) ? type : DefaultTerminalType;
        rightClick = ParseEnum(store.GetString(Keys.RightClick), RightClickAction.CopyOrPaste);
        appKeys = ParseEnum(store.GetString(Keys.AppKeys), TerminalAppKeys.CtrlShift);
    }

    static T ParseEnum<T>(string? text, T fallback) where T : struct, Enum =>
        Enum.TryParse<T>(text, true, out var value) && Enum.IsDefined(value) ? value : fallback;

    static string Stored<T>(T value) where T : struct, Enum => value.ToString().ToLowerInvariant();

    partial void OnFontNameChanged(string value) => store.Set(Keys.FontName, value);
    partial void OnFontSizeChanged(double value) => store.Set(Keys.FontSize, value);
    partial void OnThemeIdChanged(string value) => store.Set(Keys.Theme, value);
    partial void OnAltIsMetaChanged(bool value) => store.Set(Keys.AltIsMeta, value);
    partial void OnScrollbackChanged(int value) => store.Set(Keys.Scrollback, (long)value);
    partial void OnCursorShapeChanged(CursorShape value) => store.Set(Keys.CursorShape, Stored(value));
    partial void OnCursorBlinkChanged(bool value) => store.Set(Keys.CursorBlink, value);
    partial void OnBellChanged(BellMode value) => store.Set(Keys.Bell, Stored(value));
    partial void OnSelectToCopyChanged(bool value) => store.Set(Keys.SelectToCopy, value);
    partial void OnBoldIsBrightChanged(bool value) => store.Set(Keys.BoldIsBright, value);
    partial void OnAutoReconnectChanged(bool value) => store.Set(Keys.AutoReconnect, value);
    partial void OnTerminalTypeChanged(string value) => store.Set(Keys.TerminalType, value);
    partial void OnRightClickChanged(RightClickAction value) => store.Set(Keys.RightClick, Stored(value));
    partial void OnAppKeysChanged(TerminalAppKeys value) => store.Set(Keys.AppKeys, Stored(value));

    /// Everything the page draws or behaves by, as `terminal.js` reads it (see `xtermOptions`
    /// in terminal-core.js). The theme is the one the pane resolved, as it may be the host's.
    public Dictionary<string, object> PageOptions(TerminalTheme theme, bool readOnly = false) => new()
    {
        ["fontFamily"] = FontFamilyCss(),
        ["fontSize"] = FontSize,
        ["cursorStyle"] = Stored(CursorShape),
        ["cursorBlink"] = CursorBlink,
        ["scrollback"] = Scrollback,
        ["boldIsBright"] = BoldIsBright,
        ["bell"] = Stored(Bell),
        ["selectToCopy"] = SelectToCopy,
        ["rightClick"] = Stored(RightClick),
        ["appKeys"] = AppKeys == TerminalAppKeys.Ctrl ? "ctrl" : "ctrl-shift",
        ["theme"] = theme.XtermTheme(),
        ["readOnly"] = readOnly,
    };

    /// The theme to draw with under this appearance.
    public TerminalTheme Theme(bool darkAppearance) => TerminalTheme.Named(ThemeId) ?? TerminalTheme.System(darkAppearance);

    /// The theme for a host: its own when it has one that still exists, else the default.
    public TerminalTheme Theme(bool darkAppearance, string? hostThemeId) =>
        TerminalTheme.Named(hostThemeId) ?? Theme(darkAppearance);

    public void IncreaseFont() => FontSize = Math.Min(MaxFontSize, FontSize + 1);
    public void DecreaseFont() => FontSize = Math.Max(MinFontSize, FontSize - 1);
    public void ResetFont() => FontSize = DefaultFontSize;

    /// The CSS font-family the page uses.
    public string FontFamilyCss() =>
        string.IsNullOrWhiteSpace(FontName) ? DefaultFontStack : $"'{FontName.Replace("'", "")}', {DefaultFontStack}";

    /// What the picker shows for a font.
    public static string FontTitle(string name) => string.IsNullOrEmpty(name) ? "Default" : name;
}
