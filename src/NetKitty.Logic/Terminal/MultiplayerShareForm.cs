using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using NetKitty.Core.Ffi;

namespace NetKitty.Logic.Terminal;

/// A team member the share can be offered to, as a row of the Share Session form.
public sealed partial class ShareMemberChoice : ObservableObject
{
    readonly ShareOptionsForm form;
    public string AccountId { get; }
    /// The email, cleaned.
    public string Email { get; }

    [ObservableProperty] private bool isOffered;
    [ObservableProperty] private bool canType;

    internal ShareMemberChoice(ShareOptionsForm form, TeamMemberRecord member)
    {
        this.form = form;
        AccountId = member.AccountId;
        Email = UntrustedText.Visible(member.Email, 256);
    }

    /// "Can type" shows next to an offered member unless nobody may type.
    public bool ShowsCanType => IsOffered && form.Typing != ShareTyping.Nobody;

    partial void OnIsOfferedChanged(bool value)
    {
        if (!value) CanType = false;
        OnPropertyChanged(nameof(ShowsCanType));
        form.GrantsChanged();
    }

    partial void OnCanTypeChanged(bool value) => form.GrantsChanged();

    internal void TypingChanged() => OnPropertyChanged(nameof(ShowsCanType));
}

/// The Share Session form, before sharing, as `ShareOptionsForm` on the Mac. `Settings` is
/// what Start Sharing passes on.
public sealed partial class ShareOptionsForm : ObservableObject
{
    [ObservableProperty, NotifyPropertyChangedFor(nameof(Settings), nameof(CanStart))]
    private bool allowLink = true;

    [ObservableProperty, NotifyPropertyChangedFor(nameof(Settings))]
    private ShareExpiry expiry = ShareExpiry.OneHour;

    [ObservableProperty, NotifyPropertyChangedFor(nameof(Settings))]
    private ShareTyping typing = ShareTyping.Nobody;

    /// Team members to offer it to directly, without a link. Empty hides the section.
    public ObservableCollection<ShareMemberChoice> Members { get; } = [];

    public ShareSettings Settings => new()
    {
        AllowLink = AllowLink,
        Expiry = Expiry,
        Typing = Typing,
        Grants = Members.Where(m => m.IsOffered).Select(m => new TerminalShareGrant(m.AccountId, m.CanType)).ToList(),
    };

    public bool CanStart => Settings.CanStart;

    partial void OnTypingChanged(ShareTyping value)
    {
        foreach (var member in Members) member.TypingChanged();
    }

    internal void GrantsChanged()
    {
        OnPropertyChanged(nameof(Settings));
        OnPropertyChanged(nameof(CanStart));
    }

    /// Fills `Members`: everyone in this account's teams who has joined, without the account
    /// itself, each once, by email. A team whose members can't be listed is skipped, as is a
    /// server without teams.
    public async Task LoadMembers(IMultiplayerBackend backend, string? myAccountId)
    {
        TeamRecord[] teams;
        try { teams = await backend.ListTeams(); }
        catch (Exception) { return; }
        var seen = new HashSet<string>();
        var found = new List<TeamMemberRecord>();
        foreach (var team in teams.Where(t => !t.Pending))
        {
            TeamMemberRecord[] listed;
            try { listed = await backend.ListTeamMembers(team.Id); }
            catch (Exception) { continue; }
            foreach (var member in listed)
            {
                if (member.Pending || member.AccountId == myAccountId || !seen.Add(member.AccountId)) continue;
                found.Add(member);
            }
        }
        Members.Clear();
        foreach (var member in found.OrderBy(m => m.Email, StringComparer.CurrentCultureIgnoreCase))
            Members.Add(new ShareMemberChoice(this, member));
        GrantsChanged();
    }
}
