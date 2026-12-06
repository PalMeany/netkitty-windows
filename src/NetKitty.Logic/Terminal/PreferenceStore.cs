using System.Text.Json;
using System.Text.Json.Nodes;

namespace NetKitty.Logic.Terminal;

/// Small settings, as `UserDefaults` on the Mac: what the terminal, autocomplete, session
/// logs and the AI assistant remember between runs. Never a secret: those go to the
/// SecretStore.
public interface IPreferenceStore
{
    string? GetString(string key);
    bool? GetBool(string key);
    double? GetDouble(string key);
    long? GetInt(string key);
    void Set(string key, string? value);
    void Set(string key, bool value);
    void Set(string key, double value);
    void Set(string key, long value);
}

/// One JSON object in a file, written through on each change. A file that can't be read
/// counts as empty, so a damaged file costs the settings, never the launch.
public sealed class JsonPreferenceStore : IPreferenceStore
{
    readonly string path;
    readonly object gate = new();
    JsonObject values;

    public JsonPreferenceStore(string path)
    {
        this.path = path;
        values = Load(path);
    }

    /// `<data>/terminal-preferences.json`, for a run with no app model (the app passes its own
    /// preferences through `AppPreferences`).
    public static JsonPreferenceStore InDataDirectory(string dataDirectory) =>
        new(Path.Combine(dataDirectory, "terminal-preferences.json"));

    static JsonObject Load(string path)
    {
        try
        {
            return File.Exists(path) && JsonNode.Parse(File.ReadAllText(path)) is JsonObject read ? read : new JsonObject();
        }
        catch (Exception) { return new JsonObject(); }
    }

    JsonNode? Get(string key) { lock (gate) return values[key]?.DeepClone(); }

    public string? GetString(string key) => Get(key) is JsonValue v && v.TryGetValue(out string? s) ? s : null;
    public bool? GetBool(string key) => Get(key) is JsonValue v && v.TryGetValue(out bool b) ? b : null;
    public double? GetDouble(string key) => Get(key) is JsonValue v && v.TryGetValue(out double d) ? d : null;
    public long? GetInt(string key) => Get(key) is JsonValue v && v.TryGetValue(out long l) ? l : (GetDouble(key) is { } d ? (long)d : null);

    public void Set(string key, string? value) => Put(key, value is null ? null : JsonValue.Create(value));
    public void Set(string key, bool value) => Put(key, JsonValue.Create(value));
    public void Set(string key, double value) => Put(key, JsonValue.Create(value));
    public void Set(string key, long value) => Put(key, JsonValue.Create(value));

    void Put(string key, JsonNode? node)
    {
        string text;
        lock (gate)
        {
            if (node is null) values.Remove(key); else values[key] = node;
            text = values.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
        }
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var temporary = path + ".tmp";
            File.WriteAllText(temporary, text);
            File.Move(temporary, path, true);
        }
        catch (Exception) { /* settings are best effort; the value still holds for this run */ }
    }
}

/// For tests and previews.
public sealed class MemoryPreferenceStore : IPreferenceStore
{
    readonly Dictionary<string, object?> values = new();

    public string? GetString(string key) => values.GetValueOrDefault(key) as string;
    public bool? GetBool(string key) => values.GetValueOrDefault(key) as bool?;
    public double? GetDouble(string key) => values.GetValueOrDefault(key) switch { double d => d, long l => l, _ => null };
    public long? GetInt(string key) => values.GetValueOrDefault(key) switch { long l => l, double d => (long)d, _ => null };
    public void Set(string key, string? value) { if (value is null) values.Remove(key); else values[key] = value; }
    public void Set(string key, bool value) => values[key] = value;
    public void Set(string key, double value) => values[key] = value;
    public void Set(string key, long value) => values[key] = value;
}

/// The app's preferences (`AppModel.Preferences`, one file for every area) as the terminal
/// reads them.
public sealed class AppPreferences(NetKitty.Logic.App.IPreferenceStore store) : IPreferenceStore
{
    public string? GetString(string key) => store.Contains(key) ? store.GetString(key) : null;
    public bool? GetBool(string key) => store.Contains(key) ? store.GetBool(key) : null;
    public double? GetDouble(string key) => store.Contains(key) ? store.GetDouble(key) : null;
    public long? GetInt(string key) => store.Contains(key) ? store.GetInt(key) : null;
    public void Set(string key, string? value) => store.Set(key, value);
    public void Set(string key, bool value) => store.Set(key, value);
    public void Set(string key, double value) => store.Set(key, value);
    public void Set(string key, long value) => store.Set(key, (int)Math.Clamp(value, int.MinValue, int.MaxValue));
}
