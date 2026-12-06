using CommunityToolkit.Mvvm.ComponentModel;
using NetKitty.Core.Ffi;

namespace NetKitty.Logic.Vault;

/// Host Details, as the inspector edits it. Every change saves itself once the host has an
/// address and a port. A username and password typed here go into an identity made for this
/// host, since credentials live in identities; that happens only once they are finished
/// (Return, a key picked, Connect or leaving the host), so that a pause in typing never makes
/// an identity from half a username.
public sealed partial class HostEditor : ItemEditor
{
    HostRecord record;

    [ObservableProperty] private string address;
    [ObservableProperty] private string label;
    [ObservableProperty] private string? groupId;
    [ObservableProperty] private IReadOnlyList<string> tags;
    [ObservableProperty] private BackspaceMode backspace;
    [ObservableProperty] private HostProtocol protocol;
    /// The SSH port as typed.
    [ObservableProperty] private string portText;
    /// The Telnet port as typed.
    [ObservableProperty] private string telnetPortText;
    [ObservableProperty] private string keepaliveText;
    [ObservableProperty] private string? identityId;
    [ObservableProperty] private bool agentForwarding;
    [ObservableProperty] private string? startupSnippetId;
    [ObservableProperty] private IReadOnlyList<string> jumpHostIds;
    /// The proxy as typed: a half-typed one waits here rather than reaching the host.
    [ObservableProperty] private ProxyForm proxy;
    /// The environment as typed: a bad name waits here.
    [ObservableProperty] private IReadOnlyList<EnvVarRow> envRows;
    [ObservableProperty] private string? charset;
    [ObservableProperty] private string? terminalThemeId;
    [ObservableProperty] private bool? sessionLogging;
    [ObservableProperty] private string? notes;
    [ObservableProperty] private string? moshServer;

    // Credentials, until they become an identity.
    [ObservableProperty] private string username;
    [ObservableProperty] private string password = "";
    [ObservableProperty] private string? keyId;
    /// Set while new credentials are typed over an identity the host already has. The identity
    /// stays until a username is typed, so nothing is lost by looking.
    [ObservableProperty] private bool replacingCredentials;

    /// A host made from the omnibox connects once, as soon as it can.
    public bool ConnectWhenSaved { get; }
    bool connectedOnce;

    /// Called when a new host is first written, so that its card takes the draft's place.
    public event Action<HostRecord>? Saved;
    /// Called when the host should connect: Connect, or a draft from the omnibox once saved.
    public event Action<HostRecord>? ConnectRequested;

    public HostEditor(VaultModel vault, HostRecord host, string? username = null, bool connectWhenSaved = false, TimeSpan? delay = null)
        : base(vault, delay)
    {
        Loading = true;
        record = host.Normalized();
        ConnectWhenSaved = connectWhenSaved;
        address = record.Address;
        label = record.Label;
        groupId = record.GroupId;
        tags = record.Tags;
        backspace = BackspaceMode.From(record.Backspace);
        protocol = record.Proto();
        portText = record.Port.ToString();
        telnetPortText = record.EffectiveTelnetPort().ToString();
        keepaliveText = record.KeepaliveSecs?.ToString() ?? "";
        identityId = record.IdentityId;
        agentForwarding = record.AgentForwarding;
        startupSnippetId = record.StartupSnippetId;
        jumpHostIds = record.JumpHostIds;
        proxy = new ProxyForm(record.Proxy);
        envRows = record.Env.Select(EnvVarRow.From).ToList();
        charset = record.Charset;
        terminalThemeId = record.TerminalThemeId();
        sessionLogging = record.SessionLogging();
        notes = record.Notes;
        moshServer = record.MoshServer;
        this.username = username ?? "";
        Loading = false;
    }

    public override bool IsReadOnly => record.ReadOnly || Vault.IsViewReadOnly;
    public override string? ItemId => record.Id;

    /// The host as last saved or opened.
    public HostRecord Record => record;

    public string Title => IsNew ? "New Host" : "Host Details";

    public IdentityRecord? OwnIdentity => Vault.Identity(IdentityId);

    /// The group's identity this host uses while it has none of its own.
    public IdentityRecord? Inherited => IdentityId is null ? Vault.ResolvedIdentity(record with { IdentityId = null, GroupId = GroupId }) : null;

    public ushort? ParsedPort => ushort.TryParse(PortText.Trim(), out var p) && p > 0 ? p : null;
    public ushort? ParsedTelnetPort => ushort.TryParse(TelnetPortText.Trim(), out var p) && p > 0 ? p : null;

    public bool IsValid =>
        Address.Trim().Length > 0 && ParsedPort is not null
        && (KeepaliveText.Length == 0 || uint.TryParse(KeepaliveText, out _))
        && (Protocol != HostProtocol.Telnet || ParsedTelnetPort is not null);

    /// Connect works as soon as the draft is valid and someone can sign in; connecting saves
    /// it first. Telnet signs in at the server's own prompt.
    public bool CanConnect =>
        IsValid && (!Protocol.UsesCredentials || OwnIdentity is not null || Inherited is not null
            || Username.Trim().Length > 0);

    /// The badge's system, from what is typed.
    public HostOS OS => HostOSGuess.Guess(Label, Tags);

    /// What an identity signs in with, without showing it.
    public string IdentityKind(IdentityRecord identity) =>
        Vault.SshKey(identity.SshKeyId) is { } key ? $"key “{key.Label}”"
            : identity.Password is null ? "asks for a password" : "password";

    /// The route through the jump hosts, with the proxy as typed.
    public HostRoute Route => Vault.Route(JumpHostIds, ItemId, Proxy.Resolved(record.Proxy));

    public List<HostRecord> JumpCandidates => HostRoute.Candidates(ItemId, JumpHostIds.ToList(), Vault.Hosts);

    // MARK: Edits

    partial void OnAddressChanged(string value) => Edited();
    partial void OnLabelChanged(string value) => Edited();
    partial void OnGroupIdChanged(string? value) => Edited();
    partial void OnTagsChanged(IReadOnlyList<string> value) => Edited();
    partial void OnBackspaceChanged(BackspaceMode value) => Edited();
    partial void OnProtocolChanged(HostProtocol value) => Edited();
    partial void OnPortTextChanged(string value) => Edited();
    partial void OnTelnetPortTextChanged(string value) => Edited();
    partial void OnKeepaliveTextChanged(string value) => Edited();
    partial void OnIdentityIdChanged(string? value) => Edited();
    partial void OnAgentForwardingChanged(bool value) => Edited();
    partial void OnStartupSnippetIdChanged(string? value) => Edited();
    partial void OnJumpHostIdsChanged(IReadOnlyList<string> value) => Edited();
    partial void OnProxyChanged(ProxyForm value) => Edited();
    partial void OnEnvRowsChanged(IReadOnlyList<EnvVarRow> value) => Edited();
    partial void OnCharsetChanged(string? value) => Edited();
    partial void OnTerminalThemeIdChanged(string? value) => Edited();
    partial void OnSessionLoggingChanged(bool? value) => Edited();
    partial void OnNotesChanged(string? value) => Edited();
    partial void OnMoshServerChanged(string? value) => Edited();

    /// A key picked finishes the credentials.
    partial void OnKeyIdChanged(string? value)
    {
        if (!Loading && value is not null) CommitCredentials();
    }

    public void AddTag(string text)
    {
        var tag = text.Trim();
        if (tag.Length > 0 && !Tags.Contains(tag)) Tags = Tags.Append(tag).ToList();
    }

    public void RemoveTag(string tag) => Tags = Tags.Where(t => t != tag).ToList();

    public void AddJump(string hostId)
    {
        if (!JumpHostIds.Contains(hostId)) JumpHostIds = JumpHostIds.Append(hostId).ToList();
    }

    public void RemoveJump(string hostId) => JumpHostIds = JumpHostIds.Where(i => i != hostId).ToList();

    /// Moves a jump host a step up or down the route.
    public void MoveJump(int index, int step)
    {
        var list = JumpHostIds.ToList();
        var target = index + step;
        if (index < 0 || index >= list.Count || target < 0 || target >= list.Count) return;
        (list[index], list[target]) = (list[target], list[index]);
        JumpHostIds = list;
    }

    public void AddEnvRow() => EnvRows = EnvRows.Append(new EnvVarRow()).ToList();

    public void UpdateEnvRow(Guid id, string name, string value) =>
        EnvRows = EnvRows.Select(r => r.Id == id ? r with { Name = name, Value = value } : r).ToList();

    public void RemoveEnvRow(Guid id) => EnvRows = EnvRows.Where(r => r.Id != id).ToList();

    /// Keep: stop replacing the identity and forget what was typed.
    public void KeepCredentials()
    {
        Loading = true;
        ReplacingCredentials = false;
        Username = "";
        Password = "";
        KeyId = null;
        Loading = false;
    }

    /// Remove: the host signs in with no identity of its own.
    public void RemoveIdentity()
    {
        ReplacingCredentials = false;
        IdentityId = null;
    }

    /// Picks a saved identity instead of typing credentials.
    public void ChooseIdentity(string? id)
    {
        ReplacingCredentials = false;
        IdentityId = id;
    }

    // MARK: Saving

    /// The host as it would be saved now.
    public HostRecord Build()
    {
        var host = record with
        {
            Address = Address.Trim(),
            Label = Label.Trim().Length == 0 ? Address.Trim() : Label.Trim(),
            Port = ParsedPort ?? record.Port,
            GroupId = GroupId,
            Tags = Tags.ToArray(),
            Backspace = Backspace.Stored,
            Protocol = Protocol.ToStored(),
            KeepaliveSecs = KeepaliveText.Length == 0 ? null : uint.TryParse(KeepaliveText, out var k) ? k : record.KeepaliveSecs,
            IdentityId = IdentityId,
            AgentForwarding = AgentForwarding,
            StartupSnippetId = StartupSnippetId,
            JumpHostIds = JumpHostIds.ToArray(),
            Env = EnvVarRow.Records(EnvRows),
            Proxy = Proxy.Resolved(Vault.Host(record.Id)?.Proxy ?? record.Proxy),
            Charset = Charsets.Stored(Charset),
            Notes = string.IsNullOrEmpty(Notes) ? null : Notes,
            MoshServer = string.IsNullOrWhiteSpace(MoshServer) ? null : MoshServer,
        };
        if (Protocol == HostProtocol.Telnet && ParsedTelnetPort is { } telnet)
            host = host with { TelnetPort = telnet == HostRecordExtensions.DefaultTelnetPort ? null : telnet };
        return host.WithTerminalThemeId(TerminalThemeId).WithSessionLogging(SessionLogging);
    }

    public override void SaveNow() => Save(credentials: false);

    /// Leaving the host (the inspector closes, another card is opened) finishes the
    /// credentials too: a username typed without Return was lost before.
    public override void Leave()
    {
        Discard();
        if (IsRemoved) return;
        Save(credentials: true);
    }

    /// Return in a credential field, a key picked: the credentials become an identity now.
    public void CommitCredentials()
    {
        Discard();
        Save(credentials: true);
    }

    /// Writes the host, and with `credentials` an identity for the credentials typed here.
    /// Invalid drafts wait.
    void Save(bool credentials)
    {
        if (IsReadOnly || !IsValid) return;
        var host = Build();
        Attempt(() =>
        {
            var user = Username.Trim();
            if (credentials && (host.IdentityId is null || ReplacingCredentials) && user.Length > 0)
            {
                var identity = Drafts.Identity() with
                {
                    Label = $"{user}@{host.Label}",
                    Username = user,
                    Password = Password.Length == 0 ? null : Password,
                    SshKeyId = KeyId,
                };
                host = host with { IdentityId = Vault.Save(identity) };
                Loading = true;
                Username = "";
                Password = "";
                KeyId = null;
                ReplacingCredentials = false;
                IdentityId = host.IdentityId;
                Loading = false;
            }
            if (host.Id is not null && RecordEquality.Same(host, Vault.Host(host.Id))) return;
            var isNew = host.Id is null;
            host = host with { Id = Vault.Save(host) };
            record = host;
            if (isNew)
            {
                OnPropertyChanged(nameof(ItemId));
                OnPropertyChanged(nameof(Title));
                Saved?.Invoke(host);
            }
        });
        if (Error is null && ConnectWhenSaved && !connectedOnce && CanConnect && record.Id is not null)
        {
            connectedOnce = true;
            ConnectRequested?.Invoke(record);
        }
    }

    /// Connect: saves what is typed, credentials too, then asks to connect. False when there is
    /// nothing to connect to yet.
    public bool Connect()
    {
        Discard();
        Save(credentials: true);
        if (record.Id is null || !CanConnect) return false;
        connectedOnce = true;
        ConnectRequested?.Invoke(Vault.Host(record.Id) ?? record);
        return true;
    }

    /// A copy of this host, saved, for the inspector to open. Null when there is none to copy.
    public HostRecord? Duplicate()
    {
        Flush();
        if (Vault.Host(record.Id) is not { } saved) return null;
        HostRecord? copy = null;
        Attempt(() =>
        {
            var id = Vault.Save(saved with { Id = null, Label = $"{saved.Label} copy" });
            copy = Vault.Host(id);
        });
        return copy;
    }

    /// `address` or `address:port`, as Copy Address puts it.
    public string AddressForCopy => HostRecordExtensions.AddressText(Address.Trim(), ParsedPort ?? record.Port);
}
