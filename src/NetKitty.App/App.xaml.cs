using Microsoft.UI.Xaml;
using NetKitty.App.Settings;
using NetKitty.App.Shell;
using NetKitty.Core.Platform;
using NetKitty.Logic.App;
using NetKitty.Logic.Settings;
using NetKitty.Logic.Updates;

namespace NetKitty.App;

public partial class App : Application
{
    public static AppModel Model { get; private set; } = null!;
    public static MainWindow? MainWindow { get; private set; }
    static SettingsWindow? settingsWindow;
    /// Ends the update checks when the app closes.
    readonly CancellationTokenSource updateChecks = new();
    /// "Restart to Update" closed the window: install the update once it is closed.
    bool restartForUpdate;

    public App()
    {
        UnhandledException += (_, e) => WriteCrash(e.Exception);
        AppDomain.CurrentDomain.UnhandledException += (_, e) => WriteCrash(e.ExceptionObject as Exception);
        if (Environment.GetEnvironmentVariable("NETKITTY_EXCEPTION_LOG") == "1") LogFirstChanceExceptions();
        InitializeComponent();
    }

    /// `crash.log` in the data folder: what failed and where, for a bug report. Exceptions
    /// here never carry a secret (core errors don't, and nothing else here holds one).
    static void WriteCrash(Exception? error)
    {
        if (error is null) return;
        try
        {
            var folder = AppEnvironment.DefaultDataDirectory();
            Directory.CreateDirectory(folder);
            File.AppendAllText(Path.Combine(folder, "crash.log"), $"{DateTimeOffset.Now:O} {error}\n\n");
        }
        catch
        {
            // Nowhere to write: nothing more to do.
        }
    }

    /// Live runs only (`NETKITTY_EXCEPTION_LOG=1`, with their own data folder): every exception
    /// as it is thrown, with the stack, to `exceptions.log`. A crash in a dispatcher callback
    /// ends the process (0xC000027B) before `UnhandledException` sees it, so this is where its
    /// cause shows. Exception messages here carry no secrets (core errors don't).
    static void LogFirstChanceExceptions()
    {
        var path = Path.Combine(AppEnvironment.DefaultDataDirectory(), "exceptions.log");
        var gate = new object();
        AppDomain.CurrentDomain.FirstChanceException += (_, e) =>
        {
            try
            {
                lock (gate)
                    File.AppendAllText(path, $"{DateTimeOffset.Now:HH:mm:ss.fff} {e.Exception.GetType().FullName}: {e.Exception.Message}\n{Environment.StackTrace}\n\n");
            }
            catch
            {
                // Logging must never throw from here.
            }
        };
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        try
        {
            Launch();
        }
        catch (Exception error)
        {
            WriteCrash(error);
            throw;
        }
    }

    void Launch()
    {
        var dataDirectory = AppEnvironment.DefaultDataDirectory();
        var environment = new AppEnvironment
        {
            DataDirectory = dataDirectory,
            SecretStore = WindowsSecretStores.ForThisUser(dataDirectory),
            Preferences = new FilePreferences(Path.Combine(dataDirectory, "preferences.json")),
        };
        AppModel.UpdaterFactory = () => Updaters.ForThisProcess(SettingsPages.Version);
        Model = new AppModel(environment);
        ThemeManager.Attach(Model.Appearance);
        Model.Start();
        MainWindow = new MainWindow(Model);
        MainWindow.Closed += (_, _) =>
        {
            updateChecks.Cancel();
            settingsWindow?.Close();
            Model.Dispose();
            // The updater waits for this process to exit, installs, and starts NetKitty again.
            if (restartForUpdate) Model.Updates.ApplyAndQuit();
        };
        LiveMode.Show(MainWindow);
        // Through the window's own close, so open sessions are asked about first. If the user
        // keeps working, the update still installs the next time NetKitty starts.
        Model.Updates.RestartRequested += () =>
        {
            restartForUpdate = true;
            MainWindow.Close();
        };
        _ = Model.Updates.RunAutomaticChecks(updateChecks.Token);
    }

    /// Settings is a window of its own, as on the Mac. One at a time.
    public static void ShowSettings(string? section = null)
    {
        if (settingsWindow is null)
        {
            settingsWindow = new SettingsWindow(Model);
            settingsWindow.Closed += (_, _) => settingsWindow = null;
            if (section is not null) settingsWindow.Show(section);
            LiveMode.Show(settingsWindow);
            return;
        }
        if (section is not null) settingsWindow.Show(section);
        LiveMode.Bring(settingsWindow);
    }
}
