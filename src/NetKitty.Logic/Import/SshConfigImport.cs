using NetKitty.Core.Ffi;
using NetKitty.Logic.Vault;

namespace NetKitty.Logic.Import;

/// A saved host as the plan compares it: where it goes and who signs in.
public sealed record SavedHost(string Id, string Address, ushort Port, string? User);

/// An SSH config read for import: each host it suggests, whether the vault already has it, and
/// which the user has ticked. Hosts others jump through come along when needed.
public sealed class SshConfigReview
{
    public sealed record Row(SshConfigHostSuggestion Suggestion, string? ExistingHostId)
    {
        public string Id => Suggestion.Alias;
        public bool Exists => ExistingHostId is not null;
    }

    public IReadOnlyList<Row> Rows { get; }
    public IReadOnlyList<ImportSkip> Skipped { get; }
    public HashSet<string> Chosen { get; }

    /// `existing` is every saved host with the user it signs in as.
    public SshConfigReview(SshConfigParse parse, IEnumerable<SavedHost> existing, string localUser)
    {
        var saved = existing.ToList();
        var seen = new HashSet<string>();
        Rows = parse.Hosts.Where(s => seen.Add(s.Alias)).Select(s => new Row(s,
            SshConfigImportPlan.Match(s.Address, s.Port, SshConfigImportPlan.User(s, localUser), saved))).ToList();
        Skipped = parse.Skipped;
        Chosen = Rows.Where(r => !r.Exists).Select(r => r.Id).ToHashSet();
    }

    public bool AllChosen
    {
        get
        {
            var choosable = Rows.Where(r => !r.Exists).ToList();
            return choosable.Count > 0 && choosable.All(r => Chosen.Contains(r.Id));
        }
    }

    public void Toggle(string alias)
    {
        if (!Chosen.Remove(alias)) Chosen.Add(alias);
    }

    public void ChooseAll(bool on)
    {
        Chosen.Clear();
        if (on) Chosen.UnionWith(Rows.Where(r => !r.Exists).Select(r => r.Id));
    }

    /// Hosts not ticked that a ticked one jumps through, and so come along.
    public HashSet<string> NeededAsJumps
    {
        get
        {
            var set = SshConfigImportPlan.Closure(Chosen, Rows.Select(r => r.Suggestion));
            set.ExceptWith(Chosen);
            return set;
        }
    }

    public SshConfigImportPlan Plan => new(Rows, Chosen);

    public string Headline
    {
        get
        {
            var fresh = Rows.Count(r => !r.Exists);
            var text = Rows.Count == 0 ? "No hosts to import in this file." : Words.Counted(Rows.Count, "host");
            if (Rows.Count > 0) text += fresh == Rows.Count ? "." : $", {Rows.Count - fresh} already in your vault.";
            if (Skipped.Count > 0) text += $" {Words.Counted(Skipped.Count, "block")} left out.";
            return text;
        }
    }
}

/// The hosts to import, jump hosts before the hosts that use them.
public sealed class SshConfigImportPlan
{
    public IReadOnlyList<SshConfigReview.Row> Steps { get; }

    public SshConfigImportPlan(IEnumerable<SshConfigReview.Row> rows, IReadOnlySet<string> chosen)
    {
        var list = rows.ToList();
        var wanted = Closure(chosen, list.Select(r => r.Suggestion));
        var byAlias = new Dictionary<string, SshConfigReview.Row>();
        foreach (var row in list) byAlias.TryAdd(row.Id, row);
        var ordered = new List<SshConfigReview.Row>();
        var visiting = new HashSet<string>();
        var done = new HashSet<string>();
        void Visit(string alias)
        {
            if (done.Contains(alias) || visiting.Contains(alias) || !byAlias.TryGetValue(alias, out var row)) return;
            visiting.Add(alias);
            foreach (var jump in row.Suggestion.JumpHosts)
                if (jump.Alias is { } other && other != alias) Visit(other);
            visiting.Remove(alias);
            done.Add(alias);
            ordered.Add(row);
        }
        foreach (var row in list.Where(r => wanted.Contains(r.Id))) Visit(row.Id);
        Steps = ordered;
    }

    /// Who signs in: the config's `User`, or with a key and no user, the local user name, as
    /// OpenSSH does. With neither, NetKitty asks when connecting.
    public static string? User(SshConfigHostSuggestion suggestion, string localUser) =>
        suggestion.User ?? (suggestion.IdentityFiles.Length == 0 ? null : localUser);

    /// The aliases chosen, and every alias they jump through, on and on.
    public static HashSet<string> Closure(IEnumerable<string> chosen, IEnumerable<SshConfigHostSuggestion> suggestions)
    {
        var byAlias = new Dictionary<string, SshConfigHostSuggestion>();
        foreach (var s in suggestions) byAlias.TryAdd(s.Alias, s);
        var result = new HashSet<string>();
        var frontier = new Stack<string>(chosen);
        while (frontier.TryPop(out var alias))
        {
            if (!byAlias.TryGetValue(alias, out var suggestion) || !result.Add(alias)) continue;
            foreach (var jump in suggestion.JumpHosts)
                if (jump.Alias is { } other) frontier.Push(other);
        }
        return result;
    }

    /// The saved host at this address, port and user. Names compare without case.
    public static string? Match(string address, ushort port, string? user, IEnumerable<SavedHost> saved) =>
        saved.FirstOrDefault(s => string.Equals(s.Address, address, StringComparison.OrdinalIgnoreCase) && s.Port == port && s.User == user)?.Id;
}

/// How a suggestion reads on a review row.
public static class SshConfigText
{
    /// "deploy@10.0.0.5:2222", the port left out when it is 22.
    public static string Target(string? user, string address, ushort port)
    {
        var place = port == 22 ? address : address.Contains(':') ? $"[{address}]:{port}" : $"{address}:{port}";
        return user is null ? place : $"{user}@{place}";
    }

    public static string Target(SshConfigHostSuggestion s) => Target(s.User, s.Address, s.Port);

    /// "via bastion, 10.0.0.1".
    public static string? Jumps(IReadOnlyList<SshConfigJump> jumps) =>
        jumps.Count == 0 ? null : "via " + string.Join(", ", jumps.Select(j => j.Alias ?? Target(j.User, j.Host, j.Port)));

    /// "Local 8080 → db:5432", "Remote 9000 → localhost:3000", "SOCKS 1080".
    public static string Forward(SshConfigForward forward)
    {
        var bind = IsLoopback(forward.BindAddress) ? $"{forward.BindPort}" : $"{forward.BindAddress}:{forward.BindPort}";
        if (forward.Kind == "dynamic") return $"SOCKS {bind}";
        var kind = forward.Kind == "remote" ? "Remote" : "Local";
        return $"{kind} {bind} → {forward.DestAddress ?? "localhost"}:{forward.DestPort?.ToString() ?? "?"}";
    }

    /// The key files by name: "id_ed25519, work.pem".
    public static string? Keys(IReadOnlyList<string> files) =>
        files.Count == 0 ? null : string.Join(", ", files.Select(f => f.Split('/', '\\').Last()));

    public static bool IsLoopback(string address) => address is "" or "localhost" or "127.0.0.1" or "::1";
}

/// What importing an SSH config did.
public sealed class SshConfigImportReport
{
    public List<string> HostsCreated { get; } = [];
    public List<string> HostsExisting { get; } = [];
    public List<string> JumpHostsCreated { get; } = [];
    public List<string> KeysImported { get; } = [];
    public List<string> KeysReused { get; } = [];
    public List<string> Certificates { get; } = [];
    public List<string> IdentitiesCreated { get; } = [];
    public List<string> Forwards { get; } = [];
    /// Things that did not work, each in a sentence.
    public List<string> Problems { get; } = [];

    public string Headline =>
        HostsCreated.Count == 0 && JumpHostsCreated.Count == 0
            ? HostsExisting.Count == 0 ? "Nothing was imported." : "Every host was already in your vault."
            : $"Imported {Words.Counted(HostsCreated.Count + JumpHostsCreated.Count, "host")}.";

    public List<string> Details
    {
        get
        {
            var lines = new List<string>();
            if (JumpHostsCreated.Count > 0) lines.Add($"Added {Words.Counted(JumpHostsCreated.Count, "jump host")}: {string.Join(", ", JumpHostsCreated)}.");
            if (HostsExisting.Count > 0) lines.Add($"Already in your vault, left as they are: {string.Join(", ", HostsExisting)}.");
            if (KeysImported.Count > 0) lines.Add($"Imported {Words.Counted(KeysImported.Count, "key")}: {string.Join(", ", KeysImported)}.");
            if (KeysReused.Count > 0) lines.Add($"Already in your Keychain: {string.Join(", ", KeysReused)}.");
            if (Certificates.Count > 0) lines.Add($"Attached {Words.Counted(Certificates.Count, "certificate")}.");
            if (IdentitiesCreated.Count > 0) lines.Add($"Added {Words.Counted(IdentitiesCreated.Count, "identity", "identities")}.");
            if (Forwards.Count > 0) lines.Add($"Added {Words.Counted(Forwards.Count, "port forwarding rule")}.");
            return lines;
        }
    }
}

/// Carries out a plan: keys from the files the config names, identities, jump hosts first, then
/// hosts and their forwards. Files are read only through `readFile`, only those the config
/// names, and only when `importKeys` says the user allowed it in the review.
public sealed class SshConfigImporter(VaultModel vault, string home, string localUser, Func<string, Task<string>> readFile, bool importKeys = true)
{
    const string Notes = "From SSH config";

    public async Task<SshConfigImportReport> Run(SshConfigImportPlan plan)
    {
        var report = new SshConfigImportReport();
        var idByAlias = new Dictionary<string, string>();
        var keyByPath = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        var saved = SavedHosts();

        foreach (var step in plan.Steps)
        {
            var suggestion = step.Suggestion;
            var alias = UntrustedText.SingleLine(suggestion.Alias, 200);
            var user = SshConfigImportPlan.User(suggestion, localUser);
            if (SshConfigImportPlan.Match(suggestion.Address, suggestion.Port, user, saved) is { } existing)
            {
                idByAlias[suggestion.Alias] = existing;
                report.HostsExisting.Add(alias);
                continue;
            }
            // The first key that imports signs in; the others are kept in the Keychain.
            string? keyId = null;
            if (importKeys)
            {
                foreach (var file in suggestion.IdentityFiles)
                {
                    var path = ChosenFile.Expand(file, home);
                    if (!keyByPath.TryGetValue(path, out var id))
                    {
                        id = await ImportKey(path, report);
                        keyByPath[path] = id;
                    }
                    keyId ??= id;
                }
            }
            var identityId = Identity(user, keyId, report);

            var jumpIds = new List<string>();
            var jumpsOk = true;
            foreach (var jump in suggestion.JumpHosts)
            {
                if (jump.Alias is { } other && idByAlias.TryGetValue(other, out var id)) jumpIds.Add(id);
                else if (jump.Alias is not null) jumpsOk = false;
                else if (JumpHost(jump, saved, report) is { } made) jumpIds.Add(made);
                else jumpsOk = false;
            }
            if (!jumpsOk)
            {
                report.Problems.Add($"{alias} was left out, because one of its jump hosts could not be added.");
                continue;
            }

            var host = Drafts.Host() with
            {
                Label = alias,
                Address = suggestion.Address,
                Port = suggestion.Port,
                IdentityId = identityId,
                JumpHostIds = jumpIds.ToArray(),
                AgentForwarding = suggestion.AgentForwarding,
                Env = suggestion.Env,
                Notes = suggestion.Notes.Length == 0 ? null
                    : string.Join("\n", new[] { Notes + ", left out:" }.Concat(suggestion.Notes.Select(n => "- " + n))),
            };
            string hostId;
            try
            {
                hostId = vault.Save(host);
            }
            catch (Exception e)
            {
                report.Problems.Add($"{alias} could not be saved: {ErrorText.Display(e)}");
                continue;
            }
            idByAlias[suggestion.Alias] = hostId;
            saved.Add(new SavedHost(hostId, host.Address, host.Port, identityId is null ? null : user));
            report.HostsCreated.Add(alias);

            foreach (var forward in suggestion.Forwards)
            {
                var rule = Drafts.Forward(hostId) with
                {
                    Label = $"{alias} {SshConfigText.Forward(forward)}",
                    Kind = forward.Kind,
                    BindAddress = forward.BindAddress.Length == 0 ? "127.0.0.1" : forward.BindAddress,
                    BindPort = forward.BindPort,
                    DestAddress = forward.DestAddress,
                    DestPort = forward.DestPort,
                };
                try
                {
                    vault.Save(rule);
                    report.Forwards.Add(rule.Label);
                }
                catch (Exception e)
                {
                    report.Problems.Add($"{rule.Label} could not be saved: {ErrorText.Display(e)}");
                }
            }
        }
        return report;
    }

    /// Every saved host with the user it signs in as, for matching.
    public List<SavedHost> SavedHosts() =>
        vault.Hosts.Select(h => new SavedHost(h.ItemId(), h.Address, h.Port, vault.ResolvedIdentity(h)?.Username)).ToList();

    /// Imports a key file, or finds it already in the Keychain, and its `-cert.pub`.
    async Task<string?> ImportKey(string path, SshConfigImportReport report)
    {
        var name = Path.GetFileName(path);
        string text;
        try
        {
            text = await readFile(path);
        }
        catch (Exception e)
        {
            report.Problems.Add($"Key {name}: {e.Message}");
            return null;
        }
        string? keyId = null;
        SshKeyFacts? facts = null;
        try { facts = NetkittyFfiMethods.InspectSshKey(text, null); } catch (Exception) { }
        if (facts is not null && vault.SshKeys.FirstOrDefault(k => k.FingerprintSha256 == facts.FingerprintSha256) is { } existing)
        {
            keyId = existing.Id;
            report.KeysReused.Add(existing.Label);
        }
        else
        {
            try
            {
                keyId = vault.ImportKey(name, text, null);
                report.KeysImported.Add(name);
            }
            catch (Exception)
            {
                report.Problems.Add($"Key {name} could not be imported. If it has a passphrase, import it in Keychain and pick it for the host.");
                return null;
            }
        }
        if (keyId is null) return null;
        var certificatePath = path + "-cert.pub";
        var certificateName = Path.GetFileName(certificatePath);
        if (vault.SshKey(keyId)?.CertificateOpenssh is null)
        {
            string? certificate = null;
            try { certificate = await readFile(certificatePath); } catch (Exception) { }
            if (certificate is not null)
            {
                try
                {
                    vault.SetCertificate(keyId, certificate);
                    report.Certificates.Add(certificateName);
                }
                catch (Exception e)
                {
                    report.Problems.Add($"{certificateName}: {ErrorText.Display(e)}");
                }
            }
        }
        return keyId;
    }

    /// An identity with this user and key: a saved one if there is one, else a new one.
    string? Identity(string? user, string? keyId, SshConfigImportReport report)
    {
        if (string.IsNullOrEmpty(user)) return null;
        if (vault.Identities.FirstOrDefault(i => i.Username == user && i.SshKeyId == keyId && i.Password is null) is { } existing)
            return existing.Id;
        var label = vault.SshKey(keyId) is { } key ? $"{user} · {key.Label}" : user;
        try
        {
            var id = vault.Save(Drafts.Identity() with { Label = label, Username = user, SshKeyId = keyId });
            report.IdentitiesCreated.Add(label);
            return id;
        }
        catch (Exception e)
        {
            report.Problems.Add($"Identity {label} could not be saved: {ErrorText.Display(e)}");
            return null;
        }
    }

    /// A jump host the config names by address rather than by alias: a saved one at that address,
    /// or a new host.
    string? JumpHost(SshConfigJump jump, List<SavedHost> saved, SshConfigImportReport report)
    {
        if (SshConfigImportPlan.Match(jump.Host, jump.Port, jump.User, saved) is { } id) return id;
        var host = Drafts.Host() with
        {
            Label = UntrustedText.SingleLine(jump.Host, 200),
            Address = jump.Host,
            Port = jump.Port,
            IdentityId = Identity(jump.User, null, report),
            Notes = Notes + ", as a jump host.",
        };
        try
        {
            var made = vault.Save(host);
            saved.Add(new SavedHost(made, jump.Host, jump.Port, jump.User));
            report.JumpHostsCreated.Add(SshConfigText.Target(jump.User, jump.Host, jump.Port));
            return made;
        }
        catch (Exception e)
        {
            report.Problems.Add($"Jump host {jump.Host} could not be saved: {ErrorText.Display(e)}");
            return null;
        }
    }
}
