using System.Net;
using System.Security.Cryptography;
using System.Text;
using NetKitty.Logic.Updates;
using Org.BouncyCastle.Crypto.Parameters;
using Org.BouncyCastle.Crypto.Signers;
using Org.BouncyCastle.Security;

namespace NetKitty.Tests.Updates;

/// A throwaway ed25519 key made for one test. Never the real .update-key.
sealed class TestKey
{
    readonly Ed25519PrivateKeyParameters key = new(new SecureRandom());
    public byte[] Public => key.GeneratePublicKey().GetEncoded();

    public string Sign(byte[] message)
    {
        var signer = new Ed25519Signer();
        signer.Init(true, key);
        signer.BlockUpdate(message, 0, message.Length);
        return Convert.ToBase64String(signer.GenerateSignature());
    }
}

/// A static file server in memory: path → bytes. Missing files are 404.
sealed class FakeServer : HttpMessageHandler
{
    public Dictionary<string, byte[]> Files { get; } = new();
    public List<string> Requests { get; } = new();
    /// Called before each request: lets a test change the files between two fetches.
    public Action<string>? BeforeRequest { get; set; }

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var path = request.RequestUri!.AbsolutePath;
        Requests.Add(path);
        BeforeRequest?.Invoke(path);
        var response = Files.TryGetValue(path, out var bytes)
            ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) }
            : new HttpResponseMessage(HttpStatusCode.NotFound);
        return Task.FromResult(response);
    }
}

static class Feeds
{
    public const string Base = "https://netkitty.test/download/windows/";
    public const string Dir = "/download/windows/";

    public static byte[] Package(string text) => Encoding.UTF8.GetBytes(text);

    public static string Sha256(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));

    /// A feed as vpk writes it, with one full package per version.
    public static byte[] Json(params (string Version, byte[] Package)[] releases)
    {
        var assets = releases.Select(r =>
            $$"""{"PackageId":"NetKitty.App","Version":"{{r.Version}}","Type":"Full","FileName":"NetKitty.App-{{r.Version}}-full.nupkg","SHA1":"{{Convert.ToHexString(SHA1.HashData(r.Package))}}","SHA256":"{{Sha256(r.Package)}}","Size":{{r.Package.Length}},"NotesMarkdown":"","NotesHTML":""}""");
        return Encoding.UTF8.GetBytes($$"""{"Assets":[{{string.Join(",", assets)}}]}""");
    }

    /// A server with this feed signed by `key`, and the packages.
    public static FakeServer Serve(TestKey key, params (string Version, byte[] Package)[] releases)
    {
        var server = new FakeServer();
        var feed = Json(releases);
        server.Files[Dir + "releases.win.json"] = feed;
        server.Files[Dir + "releases.win.json.sig"] = Encoding.ASCII.GetBytes(key.Sign(feed) + "\n");
        foreach (var (version, package) in releases) server.Files[$"{Dir}NetKitty.App-{version}-full.nupkg"] = package;
        return server;
    }

    public static SignedFeedSource Source(FakeServer server, params byte[][] keys) =>
        new(new Uri(Base), keys, server, TimeSpan.Zero);
}
