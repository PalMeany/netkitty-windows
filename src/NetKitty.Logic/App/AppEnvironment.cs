using NetKitty.Core.Ffi;

namespace NetKitty.Logic.App;

/// Where the app keeps its data and secrets. The app passes the Windows one; tests pass a
/// temporary folder and an in-memory store.
public sealed class AppEnvironment
{
    public required string DataDirectory { get; init; }
    public required SecretStore SecretStore { get; init; }
    public string DeviceName { get; init; } = Environment.MachineName;
    /// Preferences that are never secrets. In memory unless the app passes
    /// `FilePreferences(PreferencesPath)`, so tests leave nothing behind.
    public IPreferenceStore Preferences { get; init; } = new MemoryPreferences();

    public string DatabasePath => Path.Combine(DataDirectory, "vault.db");
    public string PreferencesPath => Path.Combine(DataDirectory, "preferences.json");

    /// `NETKITTY_DATA_DIR` moves everything, for tests and live runs; otherwise
    /// %LOCALAPPDATA%\NetKitty.
    public static string DefaultDataDirectory() =>
        Environment.GetEnvironmentVariable("NETKITTY_DATA_DIR") is { Length: > 0 } custom
            ? custom
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NetKitty");

    public void PrepareDataDirectory() => Directory.CreateDirectory(DataDirectory);
}
