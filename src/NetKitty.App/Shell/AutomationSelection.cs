using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;

namespace NetKitty.App.Shell;

/// Says which of a row of buttons is the chosen one, for UI Automation (live runs read it as
/// ItemStatus "Selected").
public static class AutomationSelection
{
    public static void Set(DependencyObject element, bool selected) =>
        AutomationProperties.SetItemStatus(element, selected ? "Selected" : "");
}
