using Org.BouncyCastle.Crypto.Parameters;
using Org.BouncyCastle.Crypto.Signers;

namespace NetKitty.Logic.Updates;

public enum FeedCheck
{
    /// One of the pinned keys signed exactly these bytes.
    Valid,
    /// There is no signature.
    Missing,
    /// The signature file is not one base64 ed25519 signature (64 bytes).
    Malformed,
    /// A signature that no pinned key made over these bytes: the feed was changed, or signed
    /// with another key.
    Invalid,
}

/// The update feed's signature: ed25519 (RFC 8032, pure) over the exact bytes of
/// `releases.win.json`, kept as one line of base64 in `releases.win.json.sig`. It is made
/// with `openssl pkeyutl -sign -rawin` by scripts/publish-windows.sh.
public static class FeedSignature
{
    public const int PublicKeyLength = 32;
    public const int SignatureLength = 64;

    /// A pinned key: 32 raw bytes in base64.
    public static byte[] ParsePublicKey(string base64)
    {
        var key = Convert.FromBase64String(base64.Trim());
        if (key.Length != PublicKeyLength) throw new ArgumentException($"an ed25519 public key is {PublicKeyLength} bytes, not {key.Length}");
        return key;
    }

    public static FeedCheck Check(ReadOnlySpan<byte> feed, string? signatureText, IReadOnlyList<byte[]> keys)
    {
        if (string.IsNullOrWhiteSpace(signatureText)) return FeedCheck.Missing;
        byte[] signature;
        try
        {
            signature = Convert.FromBase64String(signatureText.Trim());
        }
        catch (FormatException)
        {
            return FeedCheck.Malformed;
        }
        if (signature.Length != SignatureLength) return FeedCheck.Malformed;
        var message = feed.ToArray();
        foreach (var key in keys)
        {
            if (key.Length != PublicKeyLength) continue;
            var verifier = new Ed25519Signer();
            verifier.Init(false, new Ed25519PublicKeyParameters(key, 0));
            verifier.BlockUpdate(message, 0, message.Length);
            if (verifier.VerifySignature(signature)) return FeedCheck.Valid;
        }
        return FeedCheck.Invalid;
    }

    /// What the user reads when an update is refused.
    public static string Describe(FeedCheck check) => check switch
    {
        FeedCheck.Missing => "The update feed is not signed.",
        FeedCheck.Malformed => "The update feed’s signature is damaged.",
        FeedCheck.Invalid => "The update feed’s signature doesn’t match NetKitty’s key.",
        _ => "The update feed is signed.",
    };
}

/// An update was refused: its feed did not verify, or a package was not the one the
/// verified feed names. Nothing was installed.
public sealed class UpdateVerificationException(string message) : Exception(message);
