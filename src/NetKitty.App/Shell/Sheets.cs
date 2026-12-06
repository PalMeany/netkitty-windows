using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;

namespace NetKitty.App.Shell;

/// A sheet's content can refuse to close (a flow holding a pending change), and hears
/// when it is closed.
public interface ISheetContent
{
    /// False while closing would throw away something that exists nowhere else.
    bool CanDismiss => true;
    void Dismissed() { }
}

/// Sheets as on the Mac: a card over a dimmed window, one at a time, stacked when one opens
/// another. Escape closes the top one, if it allows. Unlike ContentDialog, a sheet can ask a
/// question of its own, which sign-in needs (a vault already here, changed settings).
public sealed class Sheets
{
    readonly Grid host;
    readonly Stack<(UIElement Content, Grid Layer)> stack = new();

    public Sheets(Grid host)
    {
        this.host = host;
        host.KeyDown += (_, e) =>
        {
            if (e.Key == Windows.System.VirtualKey.Escape && stack.Count > 0)
            {
                CloseTop();
                e.Handled = true;
            }
        };
    }

    /// The sheets of the window an element is in.
    public static Sheets? For(FrameworkElement element) =>
        element.XamlRoot is { } root && registry.TryGetValue(root, out var sheets) ? sheets : App.MainWindow?.Sheets;

    static readonly Dictionary<XamlRoot, Sheets> registry = new();
    public void Register(XamlRoot root) => registry[root] = this;

    public bool IsShowing(UIElement content) => stack.Any(s => s.Content == content);
    public bool IsOpen => stack.Count > 0;

    public void Show(UIElement content, double width = 480)
    {
        if (IsShowing(content)) return;
        var layer = new Grid { Background = new SolidColorBrush(Microsoft.UI.Colors.Black) { Opacity = 0.35 } };
        // A click on the dimmed part does nothing, as with a Mac sheet.
        layer.PointerPressed += (_, e) => e.Handled = true;
        var card = new Border
        {
            Style = (Style)Application.Current.Resources["NkOverlayStyle"],
            Width = width,
            MaxHeight = 760,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Child = new ScrollViewer
            {
                Content = new Border { Padding = new Thickness(24), Child = content },
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            },
        };
        card.Shadow = new ThemeShadow();
        card.Translation = new System.Numerics.Vector3(0, 0, 32);
        AutomationProperties.SetAutomationId(card, "sheet");
        layer.Children.Add(card);
        stack.Push((content, layer));
        host.Children.Add(layer);
        host.Visibility = Visibility.Visible;
        if (content is FrameworkElement element)
            element.Loaded += (_, _) =>
            {
                if (FocusManager.FindFirstFocusableElement(card) is Control first) first.Focus(FocusState.Programmatic);
            };
    }

    public void Close(UIElement content)
    {
        if (!IsShowing(content)) return;
        var keep = new Stack<(UIElement, Grid)>();
        while (stack.Count > 0)
        {
            var top = stack.Pop();
            if (top.Content == content)
            {
                host.Children.Remove(top.Layer);
                (content as ISheetContent)?.Dismissed();
                break;
            }
            keep.Push(top);
        }
        while (keep.Count > 0) stack.Push(keep.Pop());
        if (stack.Count == 0) host.Visibility = Visibility.Collapsed;
    }

    void CloseTop()
    {
        var (content, _) = stack.Peek();
        if (content is ISheetContent { CanDismiss: false }) return;
        Close(content);
    }

    public void CloseAll()
    {
        foreach (var (content, _) in stack.ToList()) Close(content);
    }
}
