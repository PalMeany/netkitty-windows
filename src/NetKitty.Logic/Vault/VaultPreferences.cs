using System.Text.Json;

namespace NetKitty.Logic.Vault;

/// What the Vaults tab remembers between launches on this PC: Grid or List and the sort of
/// each section, and the vault in view. A small JSON file in the data folder; nothing in it is
/// secret. A missing or broken file is the defaults.
public sealed class VaultPreferences
{
    sealed class Stored
    {
        public Dictionary<string, string> Layouts { get; set; } = [];
        public Dictionary<string, string> Sorts { get; set; } = [];
        public string? SelectedVault { get; set; }
    }

    readonly string? path;
    readonly Stored stored;

    /// `path` null keeps it in memory only.
    public VaultPreferences(string? path)
    {
        this.path = path;
        stored = Load(path);
    }

    static Stored Load(string? path)
    {
        if (path is null || !File.Exists(path)) return new Stored();
        try { return JsonSerializer.Deserialize<Stored>(File.ReadAllText(path)) ?? new Stored(); }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { return new Stored(); }
    }

    void Persist()
    {
        if (path is null) return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, JsonSerializer.Serialize(stored));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // A view choice is a convenience: a full disk must not get in the way.
        }
    }

    public VaultLayout Layout(VaultViewSection section) =>
        stored.Layouts.TryGetValue(section.ToString(), out var v) && Enum.TryParse<VaultLayout>(v, out var layout) ? layout : VaultLayout.Grid;

    public void SetLayout(VaultViewSection section, VaultLayout layout)
    {
        stored.Layouts[section.ToString()] = layout.ToString();
        Persist();
    }

    public HostSort Sort(VaultViewSection section) =>
        stored.Sorts.TryGetValue(section.ToString(), out var v) && Enum.TryParse<HostSort>(v, out var sort) ? sort : HostSort.NameAscending;

    public void SetSort(VaultViewSection section, HostSort sort)
    {
        stored.Sorts[section.ToString()] = sort.ToString();
        Persist();
    }

    public string? SelectedVault
    {
        get => stored.SelectedVault;
        set { stored.SelectedVault = value; Persist(); }
    }
}
