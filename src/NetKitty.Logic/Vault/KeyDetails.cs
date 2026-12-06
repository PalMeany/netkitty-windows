using System.Globalization;
using NetKitty.Core.Ffi;

namespace NetKitty.Logic.Vault;

/// The kinds of key NetKitty can make, as the New Key panel offers them: a family, then a
/// size or curve where the family has more than one.
public enum KeyFamily { Ed25519, Rsa, Ecdsa }

public static class KeyTypes
{
    public const SshKeyType Default = SshKeyType.Ed25519;

    public static string Title(this KeyFamily family) => family switch
    {
        KeyFamily.Ed25519 => "Ed25519",
        KeyFamily.Rsa => "RSA",
        _ => "ECDSA",
    };

    /// The types in this family, the default first.
    public static SshKeyType[] Types(this KeyFamily family) => family switch
    {
        KeyFamily.Ed25519 => [SshKeyType.Ed25519],
        KeyFamily.Rsa => [SshKeyType.Rsa4096, SshKeyType.Rsa3072, SshKeyType.Rsa2048],
        _ => [SshKeyType.EcdsaP256, SshKeyType.EcdsaP384, SshKeyType.EcdsaP521],
    };

    public static string Note(this KeyFamily family) => family switch
    {
        KeyFamily.Ed25519 => "Small and fast. Every current SSH server accepts it.",
        KeyFamily.Rsa => "For older servers that only take RSA. Larger keys take a few seconds to make.",
        _ => "NIST curves, for servers that require them.",
    };

    public static KeyFamily Family(this SshKeyType type) => type switch
    {
        SshKeyType.Ed25519 => KeyFamily.Ed25519,
        SshKeyType.Rsa2048 or SshKeyType.Rsa3072 or SshKeyType.Rsa4096 => KeyFamily.Rsa,
        _ => KeyFamily.Ecdsa,
    };

    /// The size or curve alone: "4096", "P-384".
    public static string SizeTitle(this SshKeyType type) => type switch
    {
        SshKeyType.Ed25519 => "256",
        SshKeyType.Rsa2048 => "2048",
        SshKeyType.Rsa3072 => "3072",
        SshKeyType.Rsa4096 => "4096",
        SshKeyType.EcdsaP256 => "P-256",
        SshKeyType.EcdsaP384 => "P-384",
        _ => "P-521",
    };

    /// "Ed25519", "RSA 4096", "ECDSA P-256".
    public static string Title(this SshKeyType type) =>
        type.Family() == KeyFamily.Ed25519 ? type.Family().Title() : $"{type.Family().Title()} {type.SizeTitle()}";

    public static string Title(this SecurityKeyType type) => type == SecurityKeyType.Ed25519 ? "Ed25519-SK" : "ECDSA-SK";

    public static string Note(this SecurityKeyType type) => type == SecurityKeyType.Ed25519
        ? "Most keys made since 2020 support it."
        : "Every FIDO2 key supports it.";
}

/// A key's type in words, from its algorithm and public key.
public static class KeyDescription
{
    /// "ED25519", "RSA 4096", "ECDSA P-256", as the cards say it after "Type".
    public static string TypeName(string algorithm, string publicOpenssh)
    {
        algorithm = algorithm.Trim();
        var wire = publicOpenssh.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
        if (!string.IsNullOrEmpty(wire)) algorithm = wire;
        switch (algorithm)
        {
            case "": return "";
            case "ssh-ed25519" or "ed25519": return "ED25519";
            case "ecdsa": return "ECDSA";
            case "ssh-rsa" or "rsa" or "rsa-sha2-256" or "rsa-sha2-512":
                return RsaBits(publicOpenssh) is { } bits ? $"RSA {bits}" : "RSA";
            case "ecdsa-sha2-nistp256": return "ECDSA P-256";
            case "ecdsa-sha2-nistp384": return "ECDSA P-384";
            case "ecdsa-sha2-nistp521": return "ECDSA P-521";
            case "sk-ssh-ed25519@openssh.com" or "sk-ed25519": return "ED25519-SK";
            case "sk-ecdsa-sha2-nistp256@openssh.com" or "sk-ecdsa": return "ECDSA-SK";
            default: return algorithm.Replace("ssh-", "").ToUpperInvariant();
        }
    }

    /// The modulus size of an `ssh-rsa` public key line, read from its blob.
    public static int? RsaBits(string publicOpenssh)
    {
        var fields = publicOpenssh.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (fields.Length < 2) return null;
        byte[] blob;
        try { blob = Convert.FromBase64String(fields[1]); }
        catch (FormatException) { return null; }
        var reader = new SshWireReader(blob);
        var name = reader.ReadString();
        if (name is null || System.Text.Encoding.UTF8.GetString(name) != "ssh-rsa") return null;
        if (reader.ReadString() is null) return null;
        var modulus = reader.ReadString();
        if (modulus is null) return null;
        var first = Array.FindIndex(modulus, b => b != 0);
        if (first < 0) return null;
        var significant = modulus.Length - first;
        return significant * 8 - System.Numerics.BitOperations.LeadingZeroCount((uint)modulus[first]) + 24;
    }
}

/// Reads the length-prefixed strings of the SSH wire format.
public sealed class SshWireReader(byte[] bytes)
{
    int offset;

    public byte[]? ReadString()
    {
        if (offset + 4 > bytes.Length) return null;
        var length = (bytes[offset] << 24) | (bytes[offset + 1] << 16) | (bytes[offset + 2] << 8) | bytes[offset + 3];
        offset += 4;
        if (length < 0 || offset + length > bytes.Length) return null;
        var value = bytes[offset..(offset + length)];
        offset += length;
        return value;
    }
}

/// What a pasted or chosen private key looks like, before the core reads it. Only OpenSSH
/// keys are stored as they are; the others are converted, and lose their passphrase.
public enum PrivateKeyFormat { OpenSsh, Pkcs1, Pkcs8, Sec1, Putty, Unknown }

public static class PrivateKeyFormats
{
    public const string ReadableFormats = "NetKitty reads OpenSSH, PEM (PKCS#1, PKCS#8, EC) and PuTTY keys.";

    public static PrivateKeyFormat Detect(string text)
    {
        text = text.Trim();
        if (text.StartsWith("PuTTY-User-Key-File-", StringComparison.Ordinal)) return PrivateKeyFormat.Putty;
        var header = text.Split('\n', '\r').FirstOrDefault()?.Trim();
        return header switch
        {
            "-----BEGIN OPENSSH PRIVATE KEY-----" => PrivateKeyFormat.OpenSsh,
            "-----BEGIN RSA PRIVATE KEY-----" => PrivateKeyFormat.Pkcs1,
            "-----BEGIN PRIVATE KEY-----" or "-----BEGIN ENCRYPTED PRIVATE KEY-----" => PrivateKeyFormat.Pkcs8,
            "-----BEGIN EC PRIVATE KEY-----" => PrivateKeyFormat.Sec1,
            _ => PrivateKeyFormat.Unknown,
        };
    }

    public static string Title(this PrivateKeyFormat format) => format switch
    {
        PrivateKeyFormat.OpenSsh => "OpenSSH",
        PrivateKeyFormat.Pkcs1 => "PEM (PKCS#1)",
        PrivateKeyFormat.Pkcs8 => "PEM (PKCS#8)",
        PrivateKeyFormat.Sec1 => "PEM (EC)",
        PrivateKeyFormat.Putty => "PuTTY",
        _ => "Unknown",
    };

    /// Said under a key that the vault keeps in another form than it came in.
    public static string? ConversionNote(this PrivateKeyFormat format) =>
        format is PrivateKeyFormat.OpenSsh or PrivateKeyFormat.Unknown
            ? null
            : $"This {format.Title()} key is stored converted to OpenSSH format, without its passphrase. Your vault encrypts it.";
}

/// An OpenSSH certificate's facts, in the words the key's panel shows them.
public sealed class CertificateSummary
{
    public enum CertState { Valid, Expired, NotYetValid }

    public SshCertificateFacts Facts { get; }
    public CertState State { get; }

    public CertificateSummary(SshCertificateFacts facts, DateTimeOffset? now = null)
    {
        Facts = facts;
        var seconds = (ulong)Math.Max(0, (now ?? DateTimeOffset.UtcNow).ToUnixTimeSeconds());
        State = seconds >= facts.ValidBeforeSecs ? CertState.Expired
            : seconds < facts.ValidAfterSecs ? CertState.NotYetValid
            : CertState.Valid;
    }

    public bool NeverExpires => Facts.ValidBeforeSecs == ulong.MaxValue;

    /// "deploy, root", or "Any user" for a certificate with no principals.
    public string Principals => Facts.Principals.Length == 0 ? "Any user" : string.Join(", ", Facts.Principals);

    public static string DateText(DateTimeOffset date) =>
        date.ToLocalTime().ToString("d MMM yyyy, HH:mm", CultureInfo.CurrentCulture);

    static DateTimeOffset At(ulong seconds) =>
        DateTimeOffset.FromUnixTimeSeconds((long)Math.Min(seconds, 253402300799UL));

    /// "Until 1 Feb 2027", "From … until …", "Always".
    public string Validity(Func<DateTimeOffset, string>? format = null)
    {
        format ??= DateText;
        var after = At(Facts.ValidAfterSecs);
        var before = At(Facts.ValidBeforeSecs);
        return (Facts.ValidAfterSecs == 0, NeverExpires) switch
        {
            (true, true) => "Always",
            (true, false) => $"Until {format(before)}",
            (false, true) => $"From {format(after)}, never expires",
            _ => $"From {format(after)} until {format(before)}",
        };
    }

    /// Something to fix, or nothing.
    public string? Warning(Func<DateTimeOffset, string>? format = null)
    {
        format ??= DateText;
        if (!Facts.IsUserCertificate) return "This is a host certificate. Only user certificates sign in.";
        return State switch
        {
            CertState.Expired => $"Expired on {format(At(Facts.ValidBeforeSecs))}. Servers refuse it, so NetKitty signs in with the key alone. Attach a new certificate.",
            CertState.NotYetValid => $"Not valid until {format(At(Facts.ValidAfterSecs))}.",
            _ => null,
        };
    }

    /// "ssh-ed25519-cert-v01@openssh.com" → "ED25519 user certificate".
    public string TypeName
    {
        get
        {
            var name = KeyDescription.TypeName(Facts.Algorithm.Replace("-cert-v01@openssh.com", ""), "");
            return Facts.IsUserCertificate ? $"{name} user certificate" : $"{name} host certificate";
        }
    }
}
