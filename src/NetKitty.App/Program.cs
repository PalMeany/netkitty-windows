using Velopack;

namespace NetKitty.App;

/// The entry point, in place of the one the XAML compiler writes
/// (`DISABLE_XAML_GENERATED_MAIN`). Velopack runs first: when Setup, an update or the
/// uninstaller starts the app with one of its hook arguments, it does its work and exits
/// here, before any window exists. It also applies an update that was downloaded and not yet
/// installed. Then WinUI starts exactly as the generated Main would start it.
public static class Program
{
    [STAThread]
    static void Main(string[] args)
    {
        VelopackApp.Build().SetArgs(args).Run();
        XamlGeneratedProgram.XamlGeneratedMain();
    }
}
