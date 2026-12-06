using System.Text.Json;
using System.Text.Json.Nodes;

namespace NetKitty.Logic.App;

/// The few preferences the app keeps, which are never secrets: `UserDefaults` on the Mac.
/// A JSON file in the data folder in a real run; tests use `MemoryPreferences`, so they
/// leave nothing behind. Every area may keep its settings here, under its own keys.
public interface IPreferenceStore
{
    bool Contains(string key);
    string? GetString(string key);
    bool GetBool(string key, bool fallback = false);
    int GetInt(string key, int fallback = 0);
    double GetDouble(string key, double fallback = 0);
    void Set(string key, string? value);
    void Set(string key, bool value);
    void Set(string key, int value);
    void Set(string key, double value);
    void Remove(string key);
}

/// Preferences in memory, read from and written to an optional JSON file.
public class MemoryPreferences : IPreferenceStore
{
    protected readonly Dictionary<string, JsonNode?> values = new();
    readonly object gate = new();

    public bool Contains(string key) { lock (gate) return values.ContainsKey(key); }

    T? Read<T>(string key)
    {
        lock (gate)
        {
            if (!values.TryGetValue(key, out var node) || node is null) return default;
            try { return node.GetValue<T>(); } catch { return default; }
        }
    }

    public string? GetString(string key) => Read<string>(key);
    public bool GetBool(string key, bool fallback = false) => Contains(key) ? Read<bool>(key) : fallback;
    public int GetInt(string key, int fallback = 0) => Contains(key) ? Read<int>(key) : fallback;
    public double GetDouble(string key, double fallback = 0) => Contains(key) ? Read<double>(key) : fallback;

    void Put(string key, JsonNode? value)
    {
        lock (gate) values[key] = value;
        Changed();
    }

    public void Set(string key, string? value)
    {
        if (value is null) Remove(key);
        else Put(key, JsonValue.Create(value));
    }
    public void Set(string key, bool value) => Put(key, JsonValue.Create(value));
    public void Set(string key, int value) => Put(key, JsonValue.Create(value));
    public void Set(string key, double value) => Put(key, JsonValue.Create(value));

    public void Remove(string key)
    {
        bool removed;
        lock (gate) removed = values.Remove(key);
        if (removed) Changed();
    }

    protected virtual void Changed() { }

    protected JsonObject Snapshot()
    {
        lock (gate)
        {
            var o = new JsonObject();
            foreach (var (k, v) in values) o[k] = v?.DeepClone();
            return o;
        }
    }
}

/// `preferences.json` in the data folder, written whole on every change.
public sealed class FilePreferences : MemoryPreferences
{
    readonly string path;

    public FilePreferences(string path)
    {
        this.path = path;
        try
        {
            if (File.Exists(path) && JsonNode.Parse(File.ReadAllText(path)) is JsonObject stored)
                foreach (var (k, v) in stored) values[k] = v?.DeepClone();
        }
        catch
        {
            // A damaged file is replaced by the defaults on the next change.
        }
    }

    protected override void Changed()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var temporary = path + ".tmp";
            File.WriteAllText(temporary, Snapshot().ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
            File.Move(temporary, path, true);
        }
        catch
        {
            // Preferences are a convenience: failing to keep one must not stop the app.
        }
    }
}

/// The keys the shell keeps. Other areas name their own.
public static class PreferenceKeys
{
    public const string AllowInsecureServer = "allowInsecureServer";
    public const string AutoLockMinutes = "autoLockMinutes";
    public const string LockOnSleep = "lockOnSleep";
    public const string Appearance = "appearance";
    public const string IntegrityReplays = "integrityReplays";
    public const string IntegrityTampered = "integrityTampered";
    public const string IntegrityUnreadableRows = "integrityUnreadableRows";
    public const string IntegrityVaultsRefused = "integrityVaultsRefused";
    /// The vault the Vaults tab shows, once there are team vaults.
    public const string SelectedVault = "selectedVault";
}
