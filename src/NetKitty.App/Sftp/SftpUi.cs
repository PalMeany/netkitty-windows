using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using NetKitty.Logic.Sftp;

namespace NetKitty.App.Sftp;

/// Small functions the SFTP views bind to with x:Bind, and the Segoe Fluent glyphs they use.
public static class SftpUi
{
    public static Visibility Visible(bool value) => value ? Visibility.Visible : Visibility.Collapsed;
    public static Visibility Collapsed(bool value) => value ? Visibility.Collapsed : Visibility.Visible;
    public static Visibility VisibleIfText(string? value) => string.IsNullOrEmpty(value) ? Visibility.Collapsed : Visibility.Visible;
    public static Visibility VisibleIfBoth(bool a, bool b) => a && b ? Visibility.Visible : Visibility.Collapsed;
    public static bool Not(bool value) => !value;
    public static double Dimmed(bool dimmed) => dimmed ? 0.55 : 1;
    public static double PathOpacity(bool ready) => ready ? 1 : 0.45;

    /// Names each row's ListViewItem for UI Automation. The template's own name sits on the
    /// grid inside, so the item itself fell back to the data object's ToString: a screen
    /// reader read out "FileEntry { Name = …, Path = … }" for every file.
    public static void NameRows<T>(ListViewBase list, Func<T, string> name) =>
        list.ContainerContentChanging += (_, args) =>
        {
            if (args.Item is T item) AutomationProperties.SetName(args.ItemContainer, name(item));
        };

    public const string FolderGlyph = "\uE8B7";
    public const string FileGlyph = "\uE8A5";
    public const string LinkGlyph = "\uE71B";
    public const string DriveGlyph = "\uEDA2";
    public const string WarningGlyph = "\uE7BA";
    public const string LaptopGlyph = "\uE7F8";
    public const string UploadGlyph = "\uE898";
    public const string DownloadGlyph = "\uE896";
    public const string CopyGlyph = "\uE8C8";
    public const string CheckGlyph = "\uE73E";
    public const string ChevronGlyph = "\uE76C";

    public static string Glyph(TransferDirection direction) => direction switch
    {
        TransferDirection.Upload => UploadGlyph,
        TransferDirection.Download => DownloadGlyph,
        _ => CopyGlyph,
    };

    /// The letter in a host's badge, as the Mac's OS badge shows it when it knows no OS.
    public static string Initial(string title) =>
        string.IsNullOrWhiteSpace(title) ? "?" : char.ToUpperInvariant(title.Trim()[0]).ToString();

    /// The arrow beside a column header: 0 Name, 1 Date Modified, 2 Size, 3 Kind.
    public static string SortArrow(FileSort sort, int column) =>
        (int)sort.Column != column ? "" : sort.Ascending ? "\uE70E" : "\uE70D";
}
