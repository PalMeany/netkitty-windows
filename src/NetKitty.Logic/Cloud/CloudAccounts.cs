using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using CommunityToolkit.Mvvm.ComponentModel;
using NetKitty.Core.Ffi;
using NetKitty.Logic.Import;
using NetKitty.Logic.Vault;

namespace NetKitty.Logic.Cloud;

/// Cloud accounts on this PC: names and regions in a JSON file in the data folder, credentials in
/// the app's secret store (Credential Manager on Windows). Removing an account deletes its
/// credentials. Accounts stay on this PC; they do not sync.
public sealed class CloudAccountStore
{
    readonly string? path;
    readonly SecretStore secrets;
    List<CloudAccount> accounts = [];

    /// `path` null keeps the list in memory only.
    public CloudAccountStore(string? path, SecretStore secrets)
    {
        this.path = path;
        this.secrets = secrets;
        if (path is not null && File.Exists(path))
        {
            try { accounts = JsonSerializer.Deserialize<List<CloudAccount>>(File.ReadAllText(path)) ?? []; }
            catch (Exception e) when (e is IOException or JsonException) { accounts = []; }
        }
    }

    public IReadOnlyList<CloudAccount> Accounts => accounts;

    /// Saves the credentials first, so an account is never listed without them.
    public void Add(CloudAccount account, CloudCredentials credentials)
    {
        if (credentials.Provider != account.Provider) throw CloudException.MissingCredentials();
        secrets.Set(account.SecretKey, Encode(credentials));
        accounts.RemoveAll(a => a.Id == account.Id);
        accounts.Add(account);
        Persist();
    }

    /// Name, regions and the address choice. Credentials stay as they are.
    public void Update(CloudAccount account)
    {
        var index = accounts.FindIndex(a => a.Id == account.Id);
        if (index < 0) return;
        accounts[index] = account;
        Persist();
    }

    public void Remove(string id)
    {
        if (accounts.FirstOrDefault(a => a.Id == id) is not { } account) return;
        secrets.Delete(account.SecretKey);
        accounts.RemoveAll(a => a.Id == id);
        Persist();
    }

    public CloudCredentials Credentials(CloudAccount account) =>
        secrets.Get(account.SecretKey) is { } data && Decode(data) is { } credentials ? credentials : throw CloudException.MissingCredentials();

    public ICloudInventory Inventory(CloudAccount account, ICloudHttp http) => Credentials(account) switch
    {
        CloudCredentials.Aws aws => new AwsInventory(http, new SigV4.Credentials(aws.AccessKeyId, aws.SecretAccessKey), account.Regions),
        CloudCredentials.DigitalOcean digitalOcean => new DigitalOceanInventory(http, digitalOcean.Token),
        CloudCredentials.Azure azure => new AzureInventory(http, azure.TenantId, azure.ClientId, azure.ClientSecret, account.SubscriptionId ?? ""),
        _ => throw CloudException.MissingCredentials(),
    };

    void Persist()
    {
        if (path is null) return;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, JsonSerializer.Serialize(accounts));
    }

    static byte[] Encode(CloudCredentials credentials)
    {
        var obj = credentials switch
        {
            CloudCredentials.Aws a => new JsonObject { ["kind"] = "aws", ["accessKeyId"] = a.AccessKeyId, ["secretAccessKey"] = a.SecretAccessKey },
            CloudCredentials.DigitalOcean d => new JsonObject { ["kind"] = "digitalOcean", ["token"] = d.Token },
            CloudCredentials.Azure z => new JsonObject { ["kind"] = "azure", ["tenantId"] = z.TenantId, ["clientId"] = z.ClientId, ["clientSecret"] = z.ClientSecret },
            _ => throw CloudException.MissingCredentials(),
        };
        return Encoding.UTF8.GetBytes(obj.ToJsonString());
    }

    static CloudCredentials? Decode(byte[] data)
    {
        try
        {
            if (JsonNode.Parse(data) is not JsonObject obj) return null;
            string S(string key) => obj[key]?.GetValue<string>() ?? "";
            return S("kind") switch
            {
                "aws" => new CloudCredentials.Aws(S("accessKeyId"), S("secretAccessKey")),
                "digitalOcean" => new CloudCredentials.DigitalOcean(S("token")),
                "azure" => new CloudCredentials.Azure(S("tenantId"), S("clientId"), S("clientSecret")),
                _ => null,
            };
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException) { return null; }
    }
}

public sealed record CloudRefreshResult(int Updated, int Missing)
{
    public string? Summary
    {
        get
        {
            var parts = new List<string>();
            if (Updated > 0) parts.Add(Updated == 1 ? "Updated 1 address." : $"Updated {Updated} addresses.");
            if (Missing > 0) parts.Add(Missing == 1 ? "1 imported host is no longer listed." : $"{Missing} imported hosts are no longer listed.");
            return parts.Count == 0 ? null : string.Join(" ", parts);
        }
    }
}

/// Turns listed machines into hosts, and keeps imported hosts' addresses current.
public static class CloudHostSync
{
    /// Machines already imported from this account, by instance ID, with their host.
    public static Dictionary<string, HostRecord> Imported(CloudAccount account, VaultModel vault)
    {
        var found = new Dictionary<string, HostRecord>();
        foreach (var host in vault.Hosts)
            if (host.CloudSource() is { } source && source.Account == account.Id) found[source.Instance] = host;
        return found;
    }

    /// The new host for a machine: named after it, tagged with the cloud.
    public static HostRecord? Record(CloudInstance instance, CloudAccount account)
    {
        if (instance.Address(account.UsePrivateAddress) is not { } address) return null;
        var notes = new List<string> { $"Imported from {account.Provider.Title()} ({account.Name}), {instance.Id}." };
        if (instance.KeyName is { } key) notes.Add($"Launched with the key pair {key}.");
        var extra = ExtraFields.Setting(HostRecordExtensions.CloudAccountKey, account.Id, "");
        extra = ExtraFields.Setting(HostRecordExtensions.CloudInstanceKey, instance.Id, extra);
        return Drafts.Host() with
        {
            Label = instance.Label,
            Address = address,
            Tags = [account.Provider.Tag()],
            Notes = string.Join("\n", notes),
            ExtraJson = extra,
        };
    }

    /// In the account's group, and the region's group under it.
    public static IReadOnlyList<string> GroupPath(CloudInstance instance, CloudAccount account) =>
        instance.Region.Length == 0 ? [account.Name] : [account.Name, instance.Region];

    /// Saves the chosen machines as hosts. Ones imported before, or with no address, are left out.
    public static HostImportResult ImportInstances(IEnumerable<CloudInstance> instances, CloudAccount account, VaultModel vault)
    {
        var already = Imported(account, vault);
        var groups = vault.Groups.ToList();
        var identities = vault.Identities.ToList();
        return vault.Batch(core =>
        {
            var writer = new VaultImportWriter(core, groups, identities);
            var result = new HostImportResult();
            foreach (var instance in instances.Where(i => !already.ContainsKey(i.Id)))
            {
                if (Record(instance, account) is not { } record)
                {
                    result.Failures.Add($"{instance.Label}: no address");
                    continue;
                }
                try
                {
                    core.SaveHost(record with
                    {
                        GroupId = writer.GroupId(GroupPath(instance, account), null),
                        IdentityId = writer.IdentityId(instance.Username),
                    });
                    result.Hosts++;
                }
                catch (Exception e)
                {
                    result.Failures.Add($"{instance.Label}: {ErrorText.Display(e)}");
                }
            }
            result.Groups = writer.CreatedGroups;
            result.Identities = writer.CreatedIdentities;
            return result;
        });
    }

    /// Updates the addresses of hosts imported from this account to what the cloud lists now. A
    /// machine that is gone is counted, and its host is left alone.
    public static CloudRefreshResult Refresh(CloudAccount account, IReadOnlyList<CloudInstance> listed, VaultModel vault)
    {
        var byId = new Dictionary<string, CloudInstance>();
        foreach (var instance in listed) byId.TryAdd(instance.Id, instance);
        var changes = new List<HostRecord>();
        var missing = 0;
        foreach (var (instanceId, host) in Imported(account, vault))
        {
            if (!byId.TryGetValue(instanceId, out var instance))
            {
                missing++;
                continue;
            }
            if (instance.Address(account.UsePrivateAddress) is { } address && address != host.Address && !host.ReadOnly)
                changes.Add(host with { Address = address });
        }
        if (changes.Count > 0) vault.Batch(core => { foreach (var host in changes) core.SaveHost(host); });
        return new CloudRefreshResult(changes.Count, missing);
    }
}

/// What the Add Account form holds. Secrets live here only until the account is saved.
public sealed record CloudAccountForm
{
    public CloudProvider Provider { get; init; } = CloudProvider.Aws;
    public string Name { get; init; } = "";
    public string AccessKeyId { get; init; } = "";
    public string SecretAccessKey { get; init; } = "";
    public string Regions { get; init; } = "us-east-1";
    public string Token { get; init; } = "";
    public string TenantId { get; init; } = "";
    public string ClientId { get; init; } = "";
    public string ClientSecret { get; init; } = "";
    public string SubscriptionId { get; init; } = "";

    static string Clean(string value) => value.Trim();

    /// The first thing missing or wrong, or null when the account can be saved.
    public string? Problem
    {
        get
        {
            switch (Provider)
            {
                case CloudProvider.Aws:
                    if (Clean(AccessKeyId).Length == 0 || Clean(SecretAccessKey).Length == 0) return "Enter the access key ID and secret.";
                    var list = CloudField.Regions(Regions);
                    if (list.Count == 0) return "Add at least one region, such as us-east-1.";
                    if (list.FirstOrDefault(r => !CloudField.IsRegion(r)) is { } bad) return $"{bad} is not a region name.";
                    break;
                case CloudProvider.DigitalOcean:
                    if (Clean(Token).Length == 0) return "Enter a personal access token.";
                    break;
                default:
                    if (new[] { TenantId, ClientId, ClientSecret, SubscriptionId }.Any(v => Clean(v).Length == 0))
                        return "Enter the tenant, client ID, client secret and subscription.";
                    if (!CloudField.IsAzureId(Clean(TenantId))) return "The tenant ID is not valid.";
                    if (!CloudField.IsAzureId(Clean(SubscriptionId))) return "The subscription ID is not valid.";
                    break;
            }
            return null;
        }
    }

    public (CloudAccount, CloudCredentials)? Make()
    {
        if (Problem is not null) return null;
        var label = Clean(Name).Length == 0 ? Provider.Title() : Clean(Name);
        return Provider switch
        {
            CloudProvider.Aws => (new CloudAccount { Provider = Provider, Name = label, Regions = CloudField.Regions(Regions) },
                new CloudCredentials.Aws(Clean(AccessKeyId), Clean(SecretAccessKey))),
            CloudProvider.DigitalOcean => (new CloudAccount { Provider = Provider, Name = label }, new CloudCredentials.DigitalOcean(Clean(Token))),
            _ => (new CloudAccount { Provider = Provider, Name = label, SubscriptionId = Clean(SubscriptionId) },
                new CloudCredentials.Azure(Clean(TenantId), Clean(ClientId), Clean(ClientSecret))),
        };
    }

    public override string ToString() => $"CloudAccountForm({Provider}, {Name})";
}

/// The Cloud Import dialog: accounts on the left, the chosen account's machines on the right.
public sealed partial class CloudImportModel : ObservableObject
{
    readonly CloudAccountStore store;
    readonly ICloudHttp http;
    int loadGeneration;

    [ObservableProperty] private IReadOnlyList<CloudAccount> accounts;
    [ObservableProperty] private string? selectedId;
    [ObservableProperty] private IReadOnlyList<CloudInstance> instances = [];
    /// Instance IDs ticked for import.
    [ObservableProperty] private HashSet<string> chosen = [];
    /// Instance IDs already imported from the selected account.
    [ObservableProperty] private HashSet<string> importedIds = [];
    [ObservableProperty] private bool isLoading;
    [ObservableProperty] private string? error;
    /// The last import or refresh, in a sentence.
    [ObservableProperty] private string? status;

    public CloudImportModel(CloudAccountStore store, ICloudHttp http)
    {
        this.store = store;
        this.http = http;
        accounts = store.Accounts.ToList();
        selectedId = accounts.FirstOrDefault()?.Id;
    }

    public CloudAccount? Selected => Accounts.FirstOrDefault(a => a.Id == SelectedId);

    partial void OnSelectedIdChanged(string? oldValue, string? newValue)
    {
        if (oldValue == newValue) return;
        loadGeneration++;
        IsLoading = false;
        Instances = [];
        Chosen = [];
        ImportedIds = [];
        Status = null;
        Error = null;
    }

    public bool CanChoose(CloudInstance instance) =>
        Selected is { } account && !ImportedIds.Contains(instance.Id) && instance.Address(account.UsePrivateAddress) is not null;

    public int ChosenCount => Instances.Count(i => Chosen.Contains(i.Id) && CanChoose(i));

    public void Toggle(string id)
    {
        var set = new HashSet<string>(Chosen);
        if (!set.Remove(id)) set.Add(id);
        Chosen = set;
    }

    public bool Add(CloudAccountForm form)
    {
        if (form.Make() is not { } made)
        {
            Error = form.Problem;
            return false;
        }
        try
        {
            store.Add(made.Item1, made.Item2);
            Accounts = store.Accounts.ToList();
            SelectedId = made.Item1.Id;
            Error = null;
            return true;
        }
        catch (Exception e)
        {
            Error = $"The credentials could not be saved in the credential store: {ErrorText.Display(e)}";
            return false;
        }
    }

    /// Forgets the account and deletes its credentials. Imported hosts stay.
    public void Remove(string id)
    {
        try
        {
            store.Remove(id);
            Accounts = store.Accounts.ToList();
            if (SelectedId == id) SelectedId = Accounts.FirstOrDefault()?.Id;
            Error = null;
        }
        catch (Exception e)
        {
            Error = $"The credentials could not be removed from the credential store: {ErrorText.Display(e)}";
        }
    }

    public void SetUsePrivateAddress(bool value, VaultModel vault)
    {
        if (Selected is not { } account) return;
        store.Update(account with { UsePrivateAddress = value });
        Accounts = store.Accounts.ToList();
        // Imported hosts follow the choice.
        if (Instances.Count > 0) RefreshImported(Selected!, vault);
    }

    /// Lists the selected account's machines, and brings imported hosts' addresses up to date.
    public async Task Load(VaultModel vault)
    {
        if (Selected is not { } account) return;
        var generation = ++loadGeneration;
        IsLoading = true;
        Error = null;
        Status = null;
        try
        {
            var listed = await store.Inventory(account, http).ListInstances();
            if (generation != loadGeneration) return;
            Instances = listed.OrderBy(i => i.Label, NaturalComparer.Instance).ToList();
            RefreshImported(account, vault);
            Chosen = Instances.Where(CanChoose).Select(i => i.Id).ToHashSet();
        }
        catch (Exception e)
        {
            if (generation != loadGeneration) return;
            Instances = [];
            Error = e is CloudException ? e.Message : ErrorText.Display(e);
        }
        finally
        {
            if (generation == loadGeneration) IsLoading = false;
        }
    }

    void RefreshImported(CloudAccount account, VaultModel vault)
    {
        try { Status = CloudHostSync.Refresh(account, Instances, vault).Summary; }
        catch (Exception e) { Error = ErrorText.Display(e); }
        ImportedIds = CloudHostSync.Imported(account, vault).Keys.ToHashSet();
    }

    public void ImportChosen(VaultModel vault)
    {
        if (Selected is not { } account) return;
        try
        {
            var result = CloudHostSync.ImportInstances(Instances.Where(i => Chosen.Contains(i.Id) && CanChoose(i)), account, vault);
            Status = result.Summary;
            Error = result.Failures.FirstOrDefault();
            ImportedIds = CloudHostSync.Imported(account, vault).Keys.ToHashSet();
            Chosen = Chosen.Except(ImportedIds).ToHashSet();
        }
        catch (Exception e)
        {
            Error = ErrorText.Display(e);
        }
    }
}
