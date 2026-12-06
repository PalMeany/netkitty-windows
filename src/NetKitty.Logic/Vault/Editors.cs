using CommunityToolkit.Mvvm.ComponentModel;
using NetKitty.Core.Ffi;

namespace NetKitty.Logic.Vault;

/// Group details: name, parent and the identity its hosts inherit. Saves itself once it has a
/// name.
public sealed partial class GroupEditor : ItemEditor
{
    GroupRecord record;
    [ObservableProperty] private string name;
    [ObservableProperty] private string? parentId;
    [ObservableProperty] private string? defaultIdentityId;

    public GroupEditor(VaultModel vault, GroupRecord group, TimeSpan? delay = null) : base(vault, delay)
    {
        record = group;
        name = group.Name;
        parentId = group.ParentId;
        defaultIdentityId = group.DefaultIdentityId;
    }

    public override bool IsReadOnly => record.ReadOnly || Vault.IsViewReadOnly;
    public override string? ItemId => record.Id;
    public string Title => IsNew ? "New Group" : "Group Details";

    /// The groups it may go in: any but itself and those inside it, which would make a loop.
    public List<GroupRecord> ParentChoices =>
        Vault.Groups.Where(g => record.Id is null || (g.Id != record.Id && !Vault.IsInside(g.Id, record.Id))).ToList();

    partial void OnNameChanged(string value) => Edited();
    partial void OnParentIdChanged(string? value) => Edited();
    partial void OnDefaultIdentityIdChanged(string? value) => Edited();

    public override void SaveNow()
    {
        var trimmed = Name.Trim();
        if (IsReadOnly || trimmed.Length == 0) return;
        var group = record with { Name = trimmed, ParentId = ParentId, DefaultIdentityId = DefaultIdentityId };
        if (group.Id is not null && RecordEquality.Same(group, Vault.Group(group.Id))) return;
        Attempt(() =>
        {
            var wasNew = record.Id is null;
            record = group with { Id = Vault.Save(group) };
            if (wasNew) OnPropertyChanged(nameof(ItemId));
        });
    }
}

/// An identity: a username with a key or a password. Saved as you type, once it has a name and
/// a username.
public sealed partial class IdentityEditor : ItemEditor
{
    IdentityRecord record;
    [ObservableProperty] private string label;
    [ObservableProperty] private string username;
    [ObservableProperty] private string password;
    [ObservableProperty] private string? sshKeyId;

    public IdentityEditor(VaultModel vault, IdentityRecord identity, TimeSpan? delay = null) : base(vault, delay)
    {
        record = identity;
        label = identity.Label;
        username = identity.Username;
        password = identity.Password ?? "";
        sshKeyId = identity.SshKeyId;
    }

    public override bool IsReadOnly => record.ReadOnly || Vault.IsViewReadOnly;
    public override string? ItemId => record.Id;
    public string Title => IsNew ? "New Identity" : "Identity";

    /// "No host uses this identity yet.", "3 hosts use this identity."
    public string? UsageText
    {
        get
        {
            if (record.Id is not { } id) return null;
            var count = KeychainListing.HostCount(id, Vault);
            return count == 0 ? "No host uses this identity yet."
                : $"{count} {(count == 1 ? "host uses" : "hosts use")} this identity.";
        }
    }

    partial void OnLabelChanged(string value) => Edited();
    partial void OnUsernameChanged(string value) => Edited();
    partial void OnPasswordChanged(string value) => Edited();
    partial void OnSshKeyIdChanged(string? value) => Edited();

    public override void SaveNow()
    {
        var identity = record with
        {
            Label = Label.Trim(),
            Username = Username.Trim(),
            Password = Password.Length == 0 ? null : Password,
            SshKeyId = SshKeyId,
        };
        if (IsReadOnly || identity.Label.Length == 0 || identity.Username.Length == 0) return;
        if (identity.Id is not null && RecordEquality.Same(identity, Vault.Identity(identity.Id))) return;
        Attempt(() =>
        {
            var wasNew = record.Id is null;
            record = identity with { Id = Vault.Save(identity) };
            if (wasNew) OnPropertyChanged(nameof(ItemId));
        });
    }
}

/// A saved key: only its name changes here. The private half is never shown.
public sealed partial class KeyEditor : ItemEditor
{
    readonly SshKeyRecord record;
    [ObservableProperty] private string label;

    public KeyEditor(VaultModel vault, SshKeyRecord key, TimeSpan? delay = null) : base(vault, delay)
    {
        record = key;
        label = key.Label;
    }

    public override bool IsReadOnly => record.ReadOnly || Vault.IsViewReadOnly;
    public override string? ItemId => record.Id;

    /// The key as saved now, with its certificate.
    public SshKeyRecord Current => Vault.SshKey(record.Id) ?? record;

    public string TypeText => KeychainListing.KeyType(Current).Replace("Type ", "");

    partial void OnLabelChanged(string value) => Edited();

    public override void SaveNow()
    {
        var trimmed = Label.Trim();
        if (IsReadOnly || trimmed.Length == 0 || Vault.SshKey(record.Id) is not { } existing || existing.Label == trimmed) return;
        Attempt(() => Vault.Save(existing with { Label = trimmed }));
    }
}

/// A snippet's details: name, package, script and tags, saved as you type, and the hosts to
/// run it on. A snippet with no script is not worth keeping, so a blank draft is never saved.
public sealed partial class SnippetEditor : ItemEditor
{
    SnippetRecord record;
    [ObservableProperty] private string label;
    [ObservableProperty] private string script;
    [ObservableProperty] private string package;
    [ObservableProperty] private IReadOnlyList<string> tags;
    [ObservableProperty] private IReadOnlyList<string> targets;

    public event Action<SnippetRecord>? Saved;

    public SnippetEditor(VaultModel vault, SnippetRecord snippet, TimeSpan? delay = null) : base(vault, delay)
    {
        record = snippet.Normalized();
        label = record.Label;
        script = record.Script;
        package = SnippetText.Package(record) ?? "";
        tags = record.Tags;
        targets = record.TargetHostIds;
    }

    public override bool IsReadOnly => record.ReadOnly || Vault.IsViewReadOnly;
    public override string? ItemId => record.Id;
    public string Title => IsNew ? "New Snippet" : "Snippet";
    public bool HasScript => Script.Trim().Length > 0;

    /// The saved targets whose hosts are still in the vault, in order.
    public List<string> LiveTargets => SnippetText.LiveTargets(Targets, Vault.Hosts);

    public string RunTitle => LiveTargets.Count > 1 ? $"Run on {LiveTargets.Count} hosts" : "Run";
    public bool CanRun => LiveTargets.Count > 0 && HasScript;

    partial void OnLabelChanged(string value) => Edited();
    partial void OnScriptChanged(string value) => Edited();
    partial void OnPackageChanged(string value) => Edited();
    partial void OnTagsChanged(IReadOnlyList<string> value) => Edited();
    partial void OnTargetsChanged(IReadOnlyList<string> value) => Edited();

    public void AddTag(string text)
    {
        var tag = text.Trim();
        if (tag.Length > 0 && !Tags.Contains(tag)) Tags = Tags.Append(tag).ToList();
    }

    public void RemoveTag(string tag) => Tags = Tags.Where(t => t != tag).ToList();
    public void AddTarget(string hostId) => Targets = LiveTargets.Append(hostId).Distinct().ToList();
    public void RemoveTarget(string hostId) => Targets = LiveTargets.Where(t => t != hostId).ToList();

    SnippetRecord Build() => (record with
    {
        Label = Label.Trim(),
        Script = Script,
        Tags = Tags.ToArray(),
        TargetHostIds = LiveTargets.ToArray(),
    }).WithPackage(Package);

    public override void SaveNow()
    {
        if (IsReadOnly || !HasScript) return;
        var snippet = Build();
        if (snippet.Id is not null && RecordEquality.Same(snippet, Vault.Snippet(snippet.Id))) return;
        Attempt(() =>
        {
            var wasNew = record.Id is null;
            record = snippet with { Id = Vault.Save(snippet) };
            if (wasNew)
            {
                OnPropertyChanged(nameof(ItemId));
                Saved?.Invoke(record);
            }
        });
    }

    /// A copy with everything typed so far, saved, for the inspector to open.
    public SnippetRecord? Duplicate()
    {
        Flush();
        SnippetRecord? copy = null;
        var source = Build();
        Attempt(() =>
        {
            var id = Vault.Save(source with { Id = null, Label = source.Label.Length == 0 ? "" : $"{source.Label} copy" });
            copy = Vault.Snippet(id);
        });
        return copy;
    }
}

/// A port forwarding rule: the plain form, or the wizard's two steps. Saved as you type, once
/// the rule is whole.
public sealed partial class ForwardEditor : ItemEditor
{
    PortForwardRecord record;
    [ObservableProperty] private Forwards.ForwardKind kind;
    [ObservableProperty] private string label;
    [ObservableProperty] private string hostId;
    [ObservableProperty] private string bindAddress;
    [ObservableProperty] private string bindPort;
    [ObservableProperty] private string destAddress;
    [ObservableProperty] private string destPort;
    /// The wizard's step, or null for the plain form.
    [ObservableProperty] private Forwards.WizardStep? step;
    /// Set when Save Rule was pressed with fields missing, so each says what it needs.
    [ObservableProperty] private bool showsProblems;

    public ForwardEditor(VaultModel vault, PortForwardRecord forward, bool startsWizard = false, TimeSpan? delay = null) : base(vault, delay)
    {
        record = forward;
        kind = Forwards.ForwardForm.KindOf(forward);
        label = forward.Label;
        hostId = forward.HostId;
        bindAddress = forward.BindAddress;
        bindPort = forward.BindPort == 0 ? "" : forward.BindPort.ToString();
        destAddress = forward.DestAddress ?? "";
        destPort = forward.DestPort?.ToString() ?? "";
        step = startsWizard && forward.Id is null ? Forwards.WizardStep.Kind : null;
    }

    public override bool IsReadOnly => record.ReadOnly || Vault.IsViewReadOnly;
    public override string? ItemId => record.Id;
    public string Title => IsNew ? "New Port Forwarding" : "Port Forwarding";
    public PortForwardRecord Record => record;

    public IReadOnlyDictionary<Forwards.ForwardField, string> Problems => Forwards.ForwardForm.Problems(
        Kind, Label, HostId, BindAddress, BindPort, DestAddress, DestPort);

    public string? Problem => Forwards.ForwardForm.Problem(Kind, Label, HostId, BindAddress, BindPort, DestAddress, DestPort);

    public Forwards.ForwardDiagram Diagram => Forwards.ForwardWizard.Diagram(
        Kind, Vault.Host(HostId)?.Label, BindAddress, BindPort, DestAddress, DestPort);

    partial void OnKindChanged(Forwards.ForwardKind value) => Edited();
    partial void OnLabelChanged(string value) => Edited();
    partial void OnHostIdChanged(string value) => Edited();
    partial void OnBindAddressChanged(string value) => Edited();
    partial void OnBindPortChanged(string value) => Edited();
    partial void OnDestAddressChanged(string value) => Edited();
    partial void OnDestPortChanged(string value) => Edited();

    public override void SaveNow()
    {
        if (IsReadOnly || Problem is not null || !ushort.TryParse(BindPort.Trim(), out var port)) return;
        var dynamic = Kind == Forwards.ForwardKind.Dynamic;
        var rule = record with
        {
            Kind = Kind.ToString().ToLowerInvariant(),
            Label = Label.Trim(),
            HostId = HostId,
            BindAddress = BindAddress.Trim(),
            BindPort = port,
            DestAddress = dynamic ? null : DestAddress.Trim(),
            DestPort = dynamic ? null : ushort.Parse(DestPort.Trim()),
        };
        if (rule.Id is not null && RecordEquality.Same(rule, Vault.Forward(rule.Id))) return;
        Attempt(() =>
        {
            var wasNew = record.Id is null;
            record = rule with { Id = Vault.Save(rule) };
            if (wasNew) OnPropertyChanged(nameof(ItemId));
        });
    }

    /// Save Rule on the wizard's last step: every missing field says so, or the rule is saved
    /// and the inspector becomes the rule's own. True when it was saved.
    public bool FinishWizard()
    {
        if (Problems.Count > 0)
        {
            ShowsProblems = true;
            return false;
        }
        Flush();
        if (Error is not null) return false;
        ShowsProblems = false;
        Step = null;
        return true;
    }
}
