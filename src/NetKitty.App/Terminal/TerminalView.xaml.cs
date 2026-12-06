using Microsoft.UI.Xaml.Controls;
using NetKitty.Logic.Terminal;

namespace NetKitty.App.Terminal;

public sealed partial class TerminalView : UserControl
{
    public TerminalTabModel Model { get; }

    public TerminalView(TerminalTabModel model)
    {
        Model = model;
        InitializeComponent();
    }
}
