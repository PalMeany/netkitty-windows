using Microsoft.Web.WebView2.Core;
using NetKitty.Logic.Terminal;

namespace NetKitty.App.Terminal;

/// The one WebView2 environment every terminal shares, so all panes run in one browser
/// process group. Its user data folder is `<data>\WebView2`.
static class TerminalWebHost
{
    /// The page is served from the app's own Assets folder under this name; nothing loads
    /// from the network.
    public const string HostName = "netkitty.assets";

    public static readonly Uri PageUri = new($"https://{HostName}/Terminal/index.html");

    public static string AssetsFolder => Path.Combine(AppContext.BaseDirectory, "Assets");

    static Task<CoreWebView2Environment>? environment;

    public static Task<CoreWebView2Environment> Environment() => environment ??= Create();

    static async Task<CoreWebView2Environment> Create()
    {
        var folder = Path.Combine(TerminalEnvironment.Shared.DataDirectory, "WebView2");
        Directory.CreateDirectory(folder);
        var options = new CoreWebView2EnvironmentOptions
        {
            // Nothing a terminal page needs, and less to start per process.
            AdditionalBrowserArguments = "--disable-features=msSmartScreenProtection,AutofillServerCommunication",
        };
        try
        {
            return await CoreWebView2Environment.CreateWithOptionsAsync(null, folder, options);
        }
        catch
        {
            environment = null; // try again with the next pane, as after installing the runtime
            throw;
        }
    }

    /// Whether a navigation stays on the terminal page.
    public static bool IsPage(string? uri) =>
        uri is not null && Uri.TryCreate(uri, UriKind.Absolute, out var parsed)
        && parsed.Host.Equals(HostName, StringComparison.OrdinalIgnoreCase)
        && parsed.AbsolutePath.Equals(PageUri.AbsolutePath, StringComparison.OrdinalIgnoreCase);
}
