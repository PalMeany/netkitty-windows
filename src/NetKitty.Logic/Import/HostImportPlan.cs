using CommunityToolkit.Mvvm.ComponentModel;
using NetKitty.Core.Ffi;
using NetKitty.Logic.Vault;

namespace NetKitty.Logic.Import;

/// What makes two hosts the same: address, port and username.
public readonly record struct HostImportKey(string Address, ushort Port, string Username)
{
    public static HostImportKey Of(string address, ushort port, string? username) =>
        new(address.Trim().ToLowerInvariant(), port, username ?? "");

    public static HashSet<HostImportKey> Existing(VaultModel vault) =>
        vault.Hosts.Select(h => Of(h.Address, h.Port, vault.ResolvedIdentity(h)?.Username)).ToHashSet();
}

/// One row of the review: a host from the file, whether it is ticked, and why not.
public sealed record HostImportCandidate(int Id, ImportedHost Host, bool IsDuplicate, bool IsIncluded)
{
    /// Serial lines have no address to connect to, so they cannot be ticked.
    public bool CanInclude => Host.Port != 0;

    public string GroupText => string.Join(" / ", Host.GroupPath);

    /// Why the row is not ticked, or what does not come across.
    public string? Note
    {
        get
        {
            if (IsDuplicate) return "Already in your vault.";
            switch (Host.Protocol)
            {
                case ImportProtocol.Ssh: break;
                case ImportProtocol.Telnet: return "Telnet. Imported as a Telnet host.";
                case ImportProtocol.Serial: return "Serial line. Add it with Serial on the Hosts toolbar.";
                default: return $"{Host.Protocol.Title()}. NetKitty connects over SSH and Telnet only.";
            }
            if (Host.KeyFile is { } keyFile) return $"Uses the key file {keyFile.Split('\\', '/').Last()}. Add the key in Keychain.";
            return Host.Remarks.FirstOrDefault();
        }
    }
}

public sealed record HostImportResult
{
    public int Hosts { get; set; }
    public int Groups { get; set; }
    public int Identities { get; set; }
    /// One line per host the vault refused.
    public List<string> Failures { get; } = [];

    public string Summary
    {
        get
        {
            var parts = new List<string> { Hosts == 1 ? "Imported 1 host" : $"Imported {Hosts} hosts" };
            if (Groups > 0) parts.Add(Groups == 1 ? "1 group" : $"{Groups} groups");
            if (Identities > 0) parts.Add(Identities == 1 ? "1 identity" : $"{Identities} identities");
            var text = parts.Count == 1 ? parts[0] : string.Join(", ", parts.Take(parts.Count - 1)) + " and " + parts[^1];
            text += ".";
            if (Failures.Count > 0) text += Failures.Count == 1 ? " 1 host could not be saved." : $" {Failures.Count} hosts could not be saved.";
            return text;
        }
    }
}

/// The review of a file's hosts and what importing them makes.
public sealed class HostImportPlan
{
    public HostImportSource Source { get; }
    public List<HostImportCandidate> Candidates { get; }
    public int Skipped { get; }

    HostImportPlan(HostImportSource source, List<HostImportCandidate> candidates, int skipped)
    {
        Source = source;
        Candidates = candidates;
        Skipped = skipped;
    }

    /// SSH hosts not in the vault yet start ticked. A duplicate or another protocol starts
    /// unticked, and can be ticked by hand.
    public static HostImportPlan Build(HostImportParse parse, HostImportSource source, IReadOnlySet<HostImportKey> existing)
    {
        var seen = new HashSet<HostImportKey>(existing);
        var candidates = parse.Hosts.Select((host, index) =>
        {
            var duplicate = !seen.Add(HostImportKey.Of(host.Address, host.Port, host.Username));
            return new HostImportCandidate(index, host, duplicate, !duplicate && host.Protocol == ImportProtocol.Ssh && host.Port != 0);
        }).ToList();
        return new HostImportPlan(source, candidates, parse.Skipped);
    }

    public List<HostImportCandidate> Selected => Candidates.Where(c => c.IsIncluded && c.CanInclude).ToList();
    public int DuplicateCount => Candidates.Count(c => c.IsDuplicate);

    public void SetIncluded(int id, bool included)
    {
        var index = Candidates.FindIndex(c => c.Id == id);
        if (index < 0 || !Candidates[index].CanInclude) return;
        Candidates[index] = Candidates[index] with { IsIncluded = included };
    }

    /// Ticks or unticks every row that can be.
    public void SetAll(bool included)
    {
        for (var i = 0; i < Candidates.Count; i++)
            if (Candidates[i].CanInclude) Candidates[i] = Candidates[i] with { IsIncluded = included };
    }

    /// The line above the list: how many there are and what is left out.
    public string Summary
    {
        get
        {
            var parts = new List<string> { Candidates.Count == 1 ? "1 host found" : $"{Candidates.Count} hosts found" };
            if (DuplicateCount > 0) parts.Add($"{DuplicateCount} already in your vault");
            if (Skipped > 0) parts.Add(Skipped == 1 ? "1 entry with no address" : $"{Skipped} entries with no address");
            return string.Join(", ", parts) + ".";
        }
    }

    /// The record a candidate becomes, before its group and identity are filled in.
    public static HostRecord Record(ImportedHost host, HostImportSource source)
    {
        var tags = host.Tags.ToList();
        if (host.Protocol is not (ImportProtocol.Ssh or ImportProtocol.Telnet)) tags.Add(host.Protocol.ToString().ToLowerInvariant());
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var notes = new List<string> { $"Imported from {source.Title()}." };
        if (host.KeyFile is { } keyFile)
            notes.Add($"Key file on the old machine: {keyFile}. Add the key in Keychain and pick it for this host.");
        notes.AddRange(host.Remarks);
        var record = Drafts.Host() with
        {
            Label = ImportText.Trimmed(host.Label) ?? host.Address,
            Address = host.Address,
            Port = host.Protocol == ImportProtocol.Telnet ? (ushort)22 : host.Port,
            Tags = tags.Where(seen.Add).ToArray(),
            AgentForwarding = host.AgentForwarding,
            Proxy = host.Proxy,
            Notes = string.Join("\n", notes),
            ExtraJson = ExtraFields.Setting(HostRecordExtensions.ImportSourceKey, source.Tag(), ""),
        };
        if (host.Protocol == ImportProtocol.Telnet)
            record = record with { Protocol = "telnet", TelnetPort = host.Port == HostRecordExtensions.DefaultTelnetPort ? null : host.Port };
        return record;
    }

    /// Saves the ticked hosts, in groups named after the file's folders under `parentGroupId`.
    /// Only usernames come across; passwords are never in these files as NetKitty reads them.
    public HostImportResult Apply(VaultModel vault, string? parentGroupId = null)
    {
        var groups = vault.Groups.ToList();
        var identities = vault.Identities.ToList();
        return vault.Batch(core =>
        {
            var writer = new VaultImportWriter(core, groups, identities);
            var result = new HostImportResult();
            foreach (var candidate in Selected)
            {
                try
                {
                    var record = Record(candidate.Host, Source) with
                    {
                        GroupId = writer.GroupId(candidate.Host.GroupPath, parentGroupId),
                    };
                    if (candidate.Host.Protocol != ImportProtocol.Telnet)
                        record = record with { IdentityId = writer.IdentityId(candidate.Host.Username) };
                    core.SaveHost(record);
                    result.Hosts++;
                }
                catch (Exception e)
                {
                    result.Failures.Add($"{candidate.Host.Label}: {ErrorText.Display(e)}");
                }
            }
            result.Groups = writer.CreatedGroups;
            result.Identities = writer.CreatedIdentities;
            return result;
        });
    }
}

/// Finds or makes the groups and identities imported hosts go in, inside one `Batch`. Shared by
/// file and cloud imports.
public sealed class VaultImportWriter(NetKittyCore core, List<GroupRecord> groups, List<IdentityRecord> identities)
{
    public int CreatedGroups { get; private set; }
    public int CreatedIdentities { get; private set; }

    /// The group at this path below `parent`, made where missing. A group of the same name
    /// (ignoring case) is used rather than a second one.
    public string? GroupId(IReadOnlyList<string> path, string? parent)
    {
        var current = parent;
        foreach (var name in path)
        {
            if (groups.FirstOrDefault(g => g.ParentId == current && string.Equals(g.Name, name, StringComparison.OrdinalIgnoreCase)) is { } found)
            {
                current = found.Id;
                continue;
            }
            var record = Drafts.Group(current) with { Name = name };
            record = record with { Id = core.SaveGroup(record) };
            groups.Add(record);
            CreatedGroups++;
            current = record.Id;
        }
        return current;
    }

    /// An identity with only this username. One that already has just that username is used;
    /// one with a password or a key is left alone, since the import knows neither.
    public string? IdentityId(string? username)
    {
        if (ImportText.Trimmed(username) is not { } user) return null;
        if (identities.FirstOrDefault(i => i.Username == user && i.Password is null && i.SshKeyId is null) is { } found) return found.Id;
        var record = Drafts.Identity() with { Label = user, Username = user };
        record = record with { Id = core.SaveIdentity(record) };
        identities.Add(record);
        CreatedIdentities++;
        return record.Id;
    }
}

/// The Import Hosts dialog: pick a client, read what the user chose, review, import.
public sealed partial class HostImportFlow : ObservableObject
{
    public enum Step { Source, Review, Done }

    /// Larger than any session export; anything bigger is the wrong file.
    public const long MaxFileSize = 20 * 1024 * 1024;

    [ObservableProperty] private HostImportSource source = HostImportSource.Putty;
    [ObservableProperty] private HostImportPlan? plan;
    [ObservableProperty] private string? fileName;
    [ObservableProperty] private string? error;
    [ObservableProperty] private HostImportResult? result;

    public Step Current => Result is not null ? Step.Done : Plan is null ? Step.Source : Step.Review;

    partial void OnPlanChanged(HostImportPlan? value) => OnPropertyChanged(nameof(Current));
    partial void OnResultChanged(HostImportResult? value) => OnPropertyChanged(nameof(Current));

    /// Reads a file the user picked, off the UI thread.
    public async Task Read(string path, IReadOnlySet<HostImportKey> existing)
    {
        var source = Source;
        try
        {
            var parse = await Task.Run(() =>
            {
                if (new FileInfo(path).Length > MaxFileSize) throw HostImportException.Unreadable();
                return source.Parse(File.ReadAllBytes(path));
            });
            Loaded(parse, Path.GetFileName(path), existing);
        }
        catch (Exception e)
        {
            Failed(e);
        }
    }

    /// The same as `Read`, for data already in memory.
    public void Load(byte[] data, string name, IReadOnlySet<HostImportKey> existing)
    {
        try { Loaded(Source.Parse(data), name, existing); }
        catch (Exception e) { Failed(e); }
    }

    /// PuTTY's sessions on this PC, from the registry.
    public void LoadPuttySessions(IPuttySessionStore store, IReadOnlySet<HostImportKey> existing)
    {
        Source = HostImportSource.Putty;
        try
        {
            var parse = PuttyImport.FromSessions(store.ReadSessions());
            if (parse.Hosts.Count == 0) throw new HostImportException("PuTTY has no saved sessions on this PC.");
            Loaded(parse, "PuTTY sessions on this PC", existing);
        }
        catch (Exception e)
        {
            Failed(e);
        }
    }

    void Loaded(HostImportParse parse, string name, IReadOnlySet<HostImportKey> existing)
    {
        Plan = HostImportPlan.Build(parse, Source, existing);
        FileName = name;
        Error = null;
    }

    void Failed(Exception e)
    {
        Plan = null;
        Error = e is HostImportException ? e.Message : $"This file could not be read: {e.Message}";
    }

    public void ImportSelected(VaultModel vault, string? groupId)
    {
        if (Plan is null) return;
        try
        {
            Result = Plan.Apply(vault, groupId);
            Error = null;
        }
        catch (Exception e)
        {
            Error = ErrorText.Display(e);
        }
    }

    /// Back to picking a client and a file.
    public void StartOver()
    {
        Plan = null;
        FileName = null;
        Error = null;
        Result = null;
    }
}
