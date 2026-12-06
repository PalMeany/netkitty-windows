using NetKitty.Core.Ffi;

namespace NetKitty.Logic.Vault;

/// A `known_hosts` file read for import: each entry with what the vault already trusts for it,
/// and which the user has ticked. Keys new to the vault start ticked.
public sealed class KnownHostsReview
{
    public enum RowStatus { New, Trusted, Conflict }

    public sealed record Row(KnownHostsFileEntry Entry, RowStatus Status, string? TrustedFingerprint = null)
    {
        public string Id => RowId(Entry);
        public string Title => Address(Entry.Host, Entry.Port);
        public string TypeName => KeyDescription.TypeName(Entry.Algorithm, "");
    }

    public IReadOnlyList<Row> Rows { get; }
    public IReadOnlyList<ImportSkip> Skipped { get; }
    public HashSet<string> Chosen { get; }

    public KnownHostsReview(KnownHostsParse parse, IEnumerable<KnownHostRecord> trusted)
    {
        var trustedList = trusted.ToList();
        Rows = parse.Entries.Select(entry =>
        {
            var same = trustedList.Where(t => string.Equals(t.Host, entry.Host, StringComparison.OrdinalIgnoreCase)
                && t.Port == entry.Port && t.Algorithm == entry.Algorithm).ToList();
            if (same.Any(t => t.FingerprintSha256 == entry.FingerprintSha256)) return new Row(entry, RowStatus.Trusted);
            if (same.FirstOrDefault() is { } other) return new Row(entry, RowStatus.Conflict, other.FingerprintSha256);
            return new Row(entry, RowStatus.New);
        }).ToList();
        Skipped = parse.Skipped;
        Chosen = Rows.Where(r => r.Status == RowStatus.New).Select(r => r.Id).ToHashSet();
    }

    public KnownHostsFileEntry[] ChosenEntries => Rows.Where(r => Chosen.Contains(r.Id)).Select(r => r.Entry).ToArray();

    public bool AllChosen => Rows.Count > 0 && Chosen.Count == Rows.Count;

    public void Toggle(string id)
    {
        if (!Chosen.Remove(id)) Chosen.Add(id);
    }

    public void ChooseAll(bool on)
    {
        Chosen.Clear();
        if (on) Chosen.UnionWith(Rows.Select(r => r.Id));
    }

    /// "12 keys for 9 hosts.", with the lines left out.
    public string Headline
    {
        get
        {
            var hosts = Rows.Select(r => $"{r.Entry.Host.ToLowerInvariant()}:{r.Entry.Port}").Distinct().Count();
            var text = Rows.Count == 0 ? "No host keys in this file."
                : $"{Words.Counted(Rows.Count, "key")} for {Words.Counted(hosts, "host")}.";
            if (Skipped.Count > 0) text += $" {Words.Counted(Skipped.Count, "line")} left out.";
            return text;
        }
    }

    public static string RowId(KnownHostsFileEntry entry) =>
        $"{entry.Line}:{entry.Host}:{entry.Port}:{entry.Algorithm}:{entry.FingerprintSha256}";

    /// `host`, or `[host]:port` as `known_hosts` writes another port.
    public static string Address(string host, ushort port) => port == 22 ? host : $"[{host}]:{port}";
}

/// What importing `known_hosts` did, in a few lines.
public sealed class KnownHostsImportSummary(KnownHostsImport result)
{
    public KnownHostsImport Result { get; } = result;

    public string Headline => Result.Imported.Length == 0
        ? "No new keys were imported."
        : $"Imported {Words.Counted(Result.Imported.Length, "key")}. NetKitty now trusts them on all your devices.";

    public List<string> Details
    {
        get
        {
            var lines = new List<string>();
            if (Result.AlreadyTrusted > 0) lines.Add($"{Words.Counted((int)Result.AlreadyTrusted, "key")} already trusted.");
            if (Result.Conflicts.Length > 0)
                lines.Add($"{Words.Counted(Result.Conflicts.Length, "host")} already {(Result.Conflicts.Length == 1 ? "trusts" : "trust")} a different key, kept as it is.");
            if (Result.Invalid.Length > 0) lines.Add($"{Words.Counted(Result.Invalid.Length, "entry", "entries")} could not be read.");
            return lines;
        }
    }
}
