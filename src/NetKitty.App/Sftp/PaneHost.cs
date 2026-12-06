using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;

namespace NetKitty.App.Sftp;

/// Holds one side of the SFTP tab. A plain ContentControl has no automation peer, so its
/// AutomationId (sftpLeftPane, sftpRightPane) never reached UI Automation and the two sides
/// could not be told apart: this one is a named group with the side's content inside.
public sealed class PaneHost : ContentControl
{
    protected override AutomationPeer OnCreateAutomationPeer() => new PaneHostPeer(this);

    sealed class PaneHostPeer(PaneHost host) : FrameworkElementAutomationPeer(host)
    {
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Group;
        protected override string GetClassNameCore() => nameof(PaneHost);
    }
}
