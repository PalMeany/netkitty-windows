using CommunityToolkit.Mvvm.ComponentModel;

namespace NetKitty.Logic.Sftp;

/// The SFTP tab's state. Owner: sftp. STUB from the scaffold; keep `Title`.
public sealed partial class SftpTabModel : ObservableObject
{
    [ObservableProperty] private string title = "SFTP";
}
