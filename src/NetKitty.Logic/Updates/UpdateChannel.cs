namespace NetKitty.Logic.Updates;

/// Where updates come from, and the keys their feed must be signed with. See docs/updates.md.
public static class UpdateChannel
{
    /// Static files on the NetKitty server: the Velopack feed, its signature, the packages,
    /// NetKitty-Setup.exe and NetKitty-Portable.exe.
    public const string BaseUrl = "https://netkitty.dev/download/windows/";

    /// Velopack's package id. It is also the install folder, %LOCALAPPDATA%\NetKitty.App, so
    /// that it never shares a folder with the data in %LOCALAPPDATA%\NetKitty: Setup and the
    /// uninstaller own their folder outright.
    public const string PackageId = "NetKitty.App";

    /// Velopack's default channel on Windows: the feed is `releases.win.json`.
    public const string Channel = "win";

    public static string FeedFile(string? channel = null) => $"releases.{channel ?? Channel}.json";
    public static string SignatureFile(string? channel = null) => FeedFile(channel) + ".sig";

    /// The ed25519 public keys a feed may be signed with: raw 32-byte keys, base64. A feed
    /// verifies when any one of them verifies it. To rotate, ship a release that pins the old
    /// and the new key, then sign with the new one (docs/updates.md, "Rotating the key").
    /// scripts/publish-windows.sh reads the first key from this line too.
    public static readonly IReadOnlyList<string> PublicKeys =
    [
        "ZJjjJIDwrGtlcHVkIcKn7Mu3MTamUKKEzSGjdxGDDNI=",
    ];

    public static IReadOnlyList<byte[]> PinnedKeys() => PublicKeys.Select(FeedSignature.ParsePublicKey).ToList();
}
