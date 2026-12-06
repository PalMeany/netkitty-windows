using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using NetKitty.Core.Ffi;

namespace NetKitty.Logic.Vault;

/// The vault list the model reads: the core, unless a test puts a fake here.
public interface IVaultDirectory
{
    VaultRecord[] ListVaults();
    string? ItemVault(string itemId);
    void SetDefaultVault(string? vaultId);
}

sealed class CoreVaultDirectory(NetKittyCore core) : IVaultDirectory
{
    public VaultRecord[] ListVaults() => core.ListVaults();
    public string? ItemVault(string itemId) => core.ItemVault(itemId);
    public void SetDefaultVault(string? vaultId) => core.SetDefaultVault(vaultId);
}

/// The unlocked vault, as the UI sees it, as `VaultModel` on the Mac. Editors work on these
/// records directly, so `ExtraJson` and fields from newer versions go back to the core
/// unchanged. It holds nothing while locked. Owner: vault.
///
/// `Core`, `Reload()` and `Hosts` are what the shell uses.
public sealed partial class VaultModel : ObservableObject
{
    NetKittyCore? core;

    public NetKittyCore? Core
    {
        get => core;
        set
        {
            core = value;
            Directory = value is null ? null : new CoreVaultDirectory(value);
            CoreAttached?.Invoke(value);
        }
    }

    /// Lets other parts of the vault area hook the core as it arrives (the security key
    /// prompter, for one).
    public event Action<NetKittyCore?>? CoreAttached;

    /// The vault list. The core, unless a test puts a fake here.
    public IVaultDirectory? Directory { get; set; }

    /// Where the vault in view and the view choices are kept between launches.
    public VaultPreferences? Preferences { get; set; }

    /// Called after every edit made on this device, for sync to pick up.
    public Action? OnLocalChange { get; set; }

    /// Raised after every reload, on the thread that reloaded.
    public event EventHandler? Changed;

    /// The hosts of the vault in view, by name.
    public ObservableCollection<HostRecord> Hosts { get; } = new();

    [ObservableProperty] private IReadOnlyList<GroupRecord> groups = [];
    [ObservableProperty] private IReadOnlyList<IdentityRecord> identities = [];
    [ObservableProperty] private IReadOnlyList<SshKeyRecord> sshKeys = [];
    [ObservableProperty] private IReadOnlyList<KnownHostRecord> knownHosts = [];
    [ObservableProperty] private IReadOnlyList<PortForwardRecord> forwards = [];
    [ObservableProperty] private IReadOnlyList<SnippetRecord> snippets = [];
    /// Saved serial connections, which the Hosts section shows as their own cards.
    [ObservableProperty] private IReadOnlyList<SerialHostRecord> serialHosts = [];
    [ObservableProperty] private IReadOnlyList<ConflictEntry> conflicts = [];
    /// Personal and team vaults on this device: personal first, then teams by name.
    [ObservableProperty] private IReadOnlyList<VaultRecord> vaults = [];
    /// The vault in view, while there is more than one.
    [ObservableProperty] private string? selectedVaultId;

    // Every item on this device, whatever vault holds it. Lookups by ID read these, so that a
    // reference and an open session still resolve when another vault is in view.
    List<GroupRecord> everyGroup = [];
    List<HostRecord> everyHost = [];
    List<IdentityRecord> everyIdentity = [];
    List<SshKeyRecord> everySshKey = [];
    List<SnippetRecord> everySnippet = [];
    List<KnownHostRecord> everyKnownHost = [];
    List<PortForwardRecord> everyForward = [];
    Dictionary<string, string> itemVaults = [];

    static List<T> ByName<T>(IEnumerable<T> items, Func<T, string> name) =>
        items.OrderBy(name, NaturalComparer.Instance).ToList();

    /// Reads everything again. Throws when the vault can't be read (a new device has no
    /// vault until its first sync).
    public void Reload()
    {
        if (Core is null) return;
        everyGroup = ByName(Core.ListGroups(), g => g.Name);
        everyHost = ByName(Core.ListHosts().Select(h => h.Normalized()), h => h.Label);
        everyIdentity = ByName(Core.ListIdentities(), i => i.Label);
        everySshKey = ByName(Core.ListSshKeys(), k => k.Label);
        everyKnownHost = Core.ListKnownHosts().OrderBy(k => k.Host, StringComparer.Ordinal).ToList();
        everyForward = ByName(Core.ListPortForwards(), f => f.Label);
        everySnippet = ByName(Core.ListSnippets().Select(s => s.Normalized()), s => s.Label);
        SerialHosts = ByName(Core.ListSerialHosts().Select(s => s.Normalized()), s => s.Label);
        Conflicts = Core.ListConflicts().OrderByDescending(c => c.RecordedAtMs).ToList();
        ReloadVaults();
    }

    /// Forgets everything, as on lock.
    public void Clear()
    {
        everyGroup = [];
        everyHost = [];
        everyIdentity = [];
        everySshKey = [];
        everySnippet = [];
        everyKnownHost = [];
        everyForward = [];
        itemVaults = [];
        Vaults = [];
        SerialHosts = [];
        Conflicts = [];
        ApplyScope();
    }

    // MARK: Vaults

    /// Reads the vault list again, and which vault holds each item, then shows the vault in
    /// view. A device with no team vault reads no item's vault at all.
    public void ReloadVaults()
    {
        Vaults = ReadVaults();
        if (Vaults.Count > 1 && Directory is not null)
        {
            var map = new Dictionary<string, string>();
            var ids = everyGroup.Select(g => g.ItemId()).Concat(everyHost.Select(h => h.ItemId()))
                .Concat(everyIdentity.Select(i => i.ItemId())).Concat(everySshKey.Select(k => k.ItemId()))
                .Concat(everySnippet.Select(s => s.ItemId())).Concat(everyKnownHost.Select(k => k.ItemId()))
                .Concat(everyForward.Select(f => f.ItemId()));
            foreach (var id in ids.Where(i => i.Length > 0))
            {
                try { if (Directory.ItemVault(id) is { } vault) map[id] = vault; }
                catch (CoreException) { }
            }
            itemVaults = map;
        }
        else
        {
            itemVaults = [];
        }
        var wanted = SelectedVaultId ?? Preferences?.SelectedVault;
        SelectedVaultId = Vaults.Count > 1 ? (Vaults.FirstOrDefault(v => v.Id == wanted) ?? PersonalVault)?.Id : null;
        // Where new items go follows the vault in view, unless that one is read-only.
        if (SelectedVault is { Writable: true, IsDefault: false } selected)
        {
            try
            {
                Directory?.SetDefaultVault(selected.Role == "owner" ? null : selected.Id);
                Vaults = ReadVaults();
            }
            catch (CoreException) { }
        }
        ApplyScope();
    }

    List<VaultRecord> ReadVaults()
    {
        VaultRecord[] list;
        try { list = Directory?.ListVaults() ?? []; }
        catch (CoreException) { list = []; }
        return list.OrderBy(v => v.Role == "owner" ? 0 : 1)
            .ThenBy(v => v.Name ?? "", NaturalComparer.Instance).ToList();
    }

    public VaultRecord? PersonalVault => Vaults.FirstOrDefault(v => v.Role == "owner");
    public VaultRecord? SelectedVault => Vaults.FirstOrDefault(v => v.Id == SelectedVaultId);

    /// More than the personal vault is here, so the Vaults tab offers a choice.
    public bool HasTeamVaults => Vaults.Count > 1;

    /// The vault in view may only be read: a team vault with the read-only role.
    public bool IsViewReadOnly => SelectedVault?.Writable == false;

    /// A vault's name in the switcher. A team vault whose key has not come yet has none.
    public static string Title(VaultRecord vault)
    {
        if (vault.Role == "owner") return "Personal";
        var name = vault.Name?.Trim() ?? "";
        return name.Length == 0 ? "Team vault" : name;
    }

    /// The vault holding an item, while there is more than one.
    public string? VaultId(string itemId) => itemVaults.GetValueOrDefault(itemId);

    /// Shows one vault's items. New items go there too, unless it is read-only, in which case
    /// they go to the personal vault.
    public void SelectVault(string id)
    {
        var vault = Vaults.FirstOrDefault(v => v.Id == id);
        if (vault is null) return;
        Directory?.SetDefaultVault(vault.Writable && vault.Role != "owner" ? vault.Id : null);
        SelectedVaultId = vault.Id;
        if (Preferences is not null) Preferences.SelectedVault = vault.Id;
        Vaults = ReadVaults();
        ApplyScope();
    }

    void ApplyScope()
    {
        if (SelectedVaultId is not { } scope || Vaults.Count <= 1)
        {
            Show(everyGroup, everyHost, everyIdentity, everySshKey, everyKnownHost, everyForward, everySnippet);
            return;
        }
        // An item whose vault is unknown is shown with the personal vault's.
        var fallback = PersonalVault?.Id;
        List<T> InScope<T>(List<T> items, Func<T, string> id) =>
            items.Where(i => (itemVaults.GetValueOrDefault(id(i)) ?? fallback) == scope).ToList();
        Show(InScope(everyGroup, g => g.ItemId()), InScope(everyHost, h => h.ItemId()),
            InScope(everyIdentity, i => i.ItemId()), InScope(everySshKey, k => k.ItemId()),
            InScope(everyKnownHost, k => k.ItemId()), InScope(everyForward, f => f.ItemId()),
            InScope(everySnippet, s => s.ItemId()));
    }

    void Show(List<GroupRecord> groups, List<HostRecord> hosts, List<IdentityRecord> identities,
        List<SshKeyRecord> keys, List<KnownHostRecord> known, List<PortForwardRecord> forwards,
        List<SnippetRecord> snippets)
    {
        Groups = groups;
        Identities = identities;
        SshKeys = keys;
        KnownHosts = known;
        Forwards = forwards;
        Snippets = snippets;
        Hosts.Clear();
        foreach (var host in hosts) Hosts.Add(host);
        OnPropertyChanged(nameof(IsViewReadOnly));
        OnPropertyChanged(nameof(HasTeamVaults));
        Changed?.Invoke(this, EventArgs.Empty);
    }

    NetKittyCore RequireCore() => Core ?? throw new CoreException.NotInitialized();

    /// Reloads what an edit changed, and tells sync about it.
    void DidChange()
    {
        Reload();
        OnLocalChange?.Invoke();
    }

    // MARK: Saving

    public string Save(HostRecord record) { var id = RequireCore().SaveHost(record); DidChange(); return id; }
    public string Save(GroupRecord record) { var id = RequireCore().SaveGroup(record); DidChange(); return id; }
    public string Save(IdentityRecord record) { var id = RequireCore().SaveIdentity(record); DidChange(); return id; }
    public string Save(SshKeyRecord record) { var id = RequireCore().SaveSshKey(record); DidChange(); return id; }
    public string Save(PortForwardRecord record) { var id = RequireCore().SavePortForward(record); DidChange(); return id; }
    public string Save(SnippetRecord record) { var id = RequireCore().SaveSnippet(record); DidChange(); return id; }
    public string Save(SerialHostRecord record) { var id = RequireCore().SaveSerialHost(record); DidChange(); return id; }

    public void Delete(string id)
    {
        RequireCore().DeleteItem(id);
        DidChange();
    }

    /// Many saves at once, as an import makes them: one reload and one sync nudge at the end,
    /// even when a save in the middle fails.
    public T Batch<T>(Func<NetKittyCore, T> body)
    {
        var c = RequireCore();
        T result;
        try
        {
            result = body(c);
        }
        catch
        {
            try { DidChange(); } catch { /* the first error is the one to report */ }
            throw;
        }
        DidChange();
        return result;
    }

    public void Batch(Action<NetKittyCore> body) => Batch<bool>(c => { body(c); return true; });

    /// Makes an Ed25519 key.
    public string GenerateKey(string label)
    {
        var id = RequireCore().GenerateSshKey(label);
        DidChange();
        return id;
    }

    /// Makes a key of any type. RSA 4096 can take seconds, which run on a core thread.
    public async Task<string> GenerateKeyAsync(string label, SshKeyType type)
    {
        var id = await RequireCore().GenerateSshKeyOfType(label, type);
        DidChange();
        return id;
    }

    /// Makes a key on the plugged-in FIDO2 token. The token asks for a touch, and its PIN if it
    /// has one, through the app's `SecurityKeyPrompts`.
    public async Task<string> GenerateSecurityKeyAsync(string label, SecurityKeyType type, bool requirePin)
    {
        var id = await RequireCore().GenerateSecurityKey(label, type, requirePin);
        DidChange();
        return id;
    }

    /// Attaches an OpenSSH user certificate to a saved key, or removes it with null. The core
    /// checks that the certificate is for that key.
    public SshCertificateFacts SetCertificate(string keyId, string? certificateOpenssh)
    {
        var facts = RequireCore().SetSshCertificate(keyId, certificateOpenssh);
        DidChange();
        return facts;
    }

    /// Reads a `known_hosts` file's text, with every saved host as a candidate for its hashed
    /// names. Saves nothing.
    public KnownHostsParse ParseKnownHosts(string contents) => RequireCore().ParseKnownHostsForVault(contents);

    /// Trusts the chosen `known_hosts` entries. A host that already trusts another key of the
    /// same type is a conflict, and keeps its key.
    public KnownHostsImport ImportKnownHosts(KnownHostsFileEntry[] entries)
    {
        var result = RequireCore().ImportKnownHosts(entries);
        DidChange();
        return result;
    }

    public string ImportKey(string label, string privateOpenssh, string? passphrase)
    {
        var id = RequireCore().ImportSshKey(label, privateOpenssh, passphrase);
        DidChange();
        return id;
    }

    public void ReplaceKnownHost(PresentedHostKey presented)
    {
        RequireCore().ReplaceKnownHost(presented);
        DidChange();
    }

    public void RestoreConflict(long conflictId)
    {
        RequireCore().RestoreConflict(conflictId);
        DidChange();
    }

    public void DismissConflict(long conflictId)
    {
        RequireCore().DismissConflict(conflictId);
        DidChange();
    }

    // MARK: Reading

    public HostRecord? Host(string? id) => id is null ? null : everyHost.FirstOrDefault(h => h.Id == id);
    public GroupRecord? Group(string? id) => id is null ? null : everyGroup.FirstOrDefault(g => g.Id == id);
    public SshKeyRecord? SshKey(string? id) => id is null ? null : everySshKey.FirstOrDefault(k => k.Id == id);
    public IdentityRecord? Identity(string? id) => id is null ? null : everyIdentity.FirstOrDefault(i => i.Id == id);
    public SnippetRecord? Snippet(string? id) => id is null ? null : everySnippet.FirstOrDefault(s => s.Id == id);
    public SerialHostRecord? SerialHost(string? id) => id is null ? null : SerialHosts.FirstOrDefault(s => s.Id == id);
    public PortForwardRecord? Forward(string? id) => id is null ? null : everyForward.FirstOrDefault(f => f.Id == id);
    public KnownHostRecord? KnownHost(string? id) => id is null ? null : everyKnownHost.FirstOrDefault(k => k.Id == id);

    /// What a new shell on this host types first: its startup snippet, run. A snippet that has
    /// gone, or holds only spaces, types nothing.
    public byte[]? StartupInput(string hostId)
    {
        var script = Snippet(Host(hostId)?.StartupSnippetId)?.Script;
        return string.IsNullOrWhiteSpace(script) ? null : SnippetText.Bytes(script, run: true);
    }

    /// The host's identity, or the nearest group default up the tree.
    public IdentityRecord? ResolvedIdentity(HostRecord host)
    {
        if (Identity(host.IdentityId) is { } own) return own;
        var groupId = host.GroupId;
        var seen = new HashSet<string>();
        while (groupId is not null && seen.Add(groupId) && Group(groupId) is { } group)
        {
            if (Identity(group.DefaultIdentityId) is { } inherited) return inherited;
            groupId = group.ParentId;
        }
        return null;
    }

    /// The groups directly in a group, or at the top for null. A group whose parent is gone
    /// counts as at the top.
    public List<GroupRecord> ChildGroups(string? parentId) =>
        Groups.Where(g => Group(g.ParentId)?.Id == parentId).ToList();

    /// Hosts in a group, or in its subgroups. Null is every host.
    public List<HostRecord> HostsIn(string? groupId, string search)
    {
        IEnumerable<HostRecord> pool = Hosts;
        if (groupId is not null)
        {
            var ids = Descendants(groupId);
            pool = pool.Where(h => h.GroupId is not null && ids.Contains(h.GroupId));
        }
        var terms = search.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (terms.Length == 0) return pool.ToList();
        return pool.Where(h =>
        {
            var username = ResolvedIdentity(h)?.Username ?? "";
            var text = string.Join(' ', new[] { h.Label, h.Address, username }.Concat(h.Tags));
            return terms.All(t => text.Contains(t, StringComparison.CurrentCultureIgnoreCase));
        }).ToList();
    }

    HashSet<string> Descendants(string groupId)
    {
        var found = new HashSet<string> { groupId };
        var frontier = new Stack<string>([groupId]);
        while (frontier.TryPop(out var next))
            foreach (var child in everyGroup.Where(g => g.ParentId == next))
                if (child.Id is { } id && found.Add(id)) frontier.Push(id);
        return found;
    }

    /// True when `groupId` is `ancestorId` or below it.
    public bool IsInside(string? groupId, string ancestorId)
    {
        var seen = new HashSet<string>();
        var current = Group(groupId);
        while (current?.Id is { } id && seen.Add(id))
        {
            if (id == ancestorId) return true;
            current = Group(current.ParentId);
        }
        return false;
    }
}
