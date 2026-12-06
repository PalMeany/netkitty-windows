using NetKitty.Core.Ffi;

namespace NetKitty.Logic.Vault;

/// How a Vaults section orders cards. Records carry no creation time, so Termius's "newest"
/// and "oldest" orders are left out until they do.
public enum HostSort { NameAscending, NameDescending }

/// Grid or List: how a Vaults section lays out its cards.
public enum VaultLayout { Grid, List }

/// The Vaults sections with Grid, List and Sort. Each keeps its own choice, so a list of keys
/// does not turn the hosts into a list.
public enum VaultViewSection { Hosts, Keychain, Forwards, Snippets, KnownHosts }

public static class HostSortText
{
    public static string Title(this HostSort sort) => sort == HostSort.NameAscending ? "A–z" : "Z–a";
}

/// Sorting and tag filters, the same in every Vaults section.
public static class VaultListing
{
    /// By name, A–z or Z–a, the way Finder compares names (`web-2` before `web-10`). Equal
    /// names keep a stable order through `tiebreak`, so cards never swap places on redraw.
    public static List<T> Sorted<T>(IEnumerable<T> items, HostSort sort, Func<T, string> name, Func<T, string>? tiebreak = null)
    {
        var list = items.ToList();
        list.Sort((a, b) =>
        {
            var order = NaturalComparer.Instance.Compare(name(a), name(b));
            if (order == 0 && tiebreak is not null) order = string.CompareOrdinal(tiebreak(a), tiebreak(b));
            return sort == HostSort.NameAscending ? order : -order;
        });
        return list;
    }

    /// Items with any of the chosen tags. No tags chosen keeps everything.
    public static List<T> Tagged<T>(IEnumerable<T> items, IReadOnlySet<string> chosen, Func<T, IEnumerable<string>> tags) =>
        chosen.Count == 0 ? items.ToList() : items.Where(i => tags(i).Any(chosen.Contains)).ToList();

    /// Every tag in use, once each, in name order, for the filter menu.
    public static List<string> AllTags<T>(IEnumerable<T> items, Func<T, IEnumerable<string>> tags) =>
        items.SelectMany(i => tags(i) ?? []).Where(t => !string.IsNullOrEmpty(t)).Distinct()
            .OrderBy(t => t, NaturalComparer.Instance).ToList();
}

/// The Keychain section's cards: keys and identities that match a search, and the line under each.
public static class KeychainListing
{
    public static List<SshKeyRecord> Keys(IEnumerable<SshKeyRecord> keys, string query, HostSort sort = HostSort.NameAscending) =>
        VaultListing.Sorted(
            keys.Where(k => Words.MatchesAll(query, k.Label, k.Algorithm, KeyType(k), k.FingerprintSha256)),
            sort, k => k.Label, k => k.ItemId());

    public static List<IdentityRecord> Identities(IEnumerable<IdentityRecord> identities, string query, HostSort sort = HostSort.NameAscending) =>
        VaultListing.Sorted(
            identities.Where(i => Words.MatchesAll(query, i.Label, i.Username)),
            sort, i => i.Label, i => i.ItemId());

    /// "Type ED25519", as Termius writes it, with the RSA size or the ECDSA curve.
    public static string KeyType(SshKeyRecord key)
    {
        var type = KeyDescription.TypeName(key.Algorithm, key.PublicOpenssh);
        return type.Length == 0 ? "Type unknown" : $"Type {type}";
    }

    /// The card's line: the type, and whether it lives on a security key or has a certificate.
    public static string KeySubtitle(SshKeyRecord key)
    {
        var parts = new List<string> { KeyType(key) };
        if (IsSecurityKey(key)) parts.Add("Security key");
        if (key.CertificateOpenssh is not null) parts.Add("Certificate");
        return string.Join(" · ", parts);
    }

    /// A FIDO2 key: the vault holds only a handle, and the token signs.
    public static bool IsSecurityKey(SshKeyRecord key) =>
        key.Algorithm.StartsWith("sk-", StringComparison.Ordinal) || key.PublicOpenssh.StartsWith("sk-", StringComparison.Ordinal);

    /// The username, then what signs in: a key, a saved password, or a prompt.
    public static string IdentitySubtitle(IdentityRecord identity, string? keyLabel)
    {
        var parts = new List<string> { identity.Username };
        if (keyLabel is not null) parts.Add($"key {keyLabel}");
        if (identity.Password is not null) parts.Add("password");
        if (keyLabel is null && identity.Password is null) parts.Add("asks when connecting");
        return string.Join(" · ", parts.Where(p => p.Length > 0));
    }

    /// "SHA256:q3Xc2pVu9k1L…", short enough for the right of a list row.
    public static string ShortFingerprint(string fingerprint) =>
        fingerprint.Length > 20 ? fingerprint[..19] + "…" : fingerprint;

    public static string HostCountText(int count) => count switch
    {
        0 => "No hosts",
        1 => "1 host",
        _ => $"{count} hosts",
    };

    /// The hosts that sign in with this identity, directly or through their group.
    public static int HostCount(string identityId, VaultModel vault) =>
        vault.Hosts.Count(h => vault.ResolvedIdentity(h)?.Id == identityId);
}

/// Known host cards and search.
public static class KnownHostListing
{
    public static string Title(KnownHostRecord known) => known.Port == 22 ? known.Host : $"{known.Host}:{known.Port}";

    /// "ED25519 · SHA256:abcd…", short enough for a card.
    public static string Subtitle(KnownHostRecord known)
    {
        var type = known.Algorithm.Replace("ssh-", "").ToUpperInvariant();
        return $"{type} · {KeychainListing.ShortFingerprint(known.FingerprintSha256)}";
    }

    public static List<KnownHostRecord> Filter(IEnumerable<KnownHostRecord> known, string query, HostSort sort = HostSort.NameAscending) =>
        VaultListing.Sorted(
            known.Where(k => Words.MatchesAll(query, k.Host, k.Port.ToString(), k.Algorithm, k.FingerprintSha256)),
            sort, Title, k => k.ItemId());

    public static string FirstSeen(KnownHostRecord known) =>
        DateTimeOffset.TryParse(known.FirstSeenAt, System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.AssumeUniversal, out var date)
            ? date.ToLocalTime().ToString("d MMM yyyy, HH:mm", System.Globalization.CultureInfo.CurrentCulture)
            : known.FirstSeenAt;
}
