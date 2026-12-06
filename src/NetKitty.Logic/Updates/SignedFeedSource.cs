using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Velopack;
using Velopack.Logging;
using Velopack.Sources;

namespace NetKitty.Logic.Updates;

/// Velopack's update source for netkitty.dev, which trusts nothing it has not verified.
///
/// 1. The feed (`releases.win.json`) and its signature (`releases.win.json.sig`) are fetched
///    and the signature is checked against the pinned ed25519 keys before the feed is parsed.
///    A feed that does not verify is refused, and Velopack never sees it.
/// 2. A package is downloaded only if the verified feed names it, and its SHA-256 must be the
///    one that feed gives. Velopack checks the hash again before applying it.
///
/// So the chain is: pinned key → signed feed → package hash → package. HTTPS is a transport
/// here, not the thing that is trusted.
public sealed partial class SignedFeedSource : IUpdateSource
{
    /// A feed is a few KB; anything this big is not ours.
    const int MaxFeedBytes = 1 << 20;

    readonly Uri baseUri;
    readonly IReadOnlyList<byte[]> keys;
    readonly HttpClient http;
    readonly TimeSpan retryDelay;
    readonly Dictionary<string, VelopackAsset> verified = new(StringComparer.OrdinalIgnoreCase);
    readonly object gate = new();

    /// `handler` is for tests. `retryDelay`: a feed that fails to verify is fetched once more
    /// after this long, because a publish replaces the feed and its signature one after the
    /// other and a check can fall between the two.
    public SignedFeedSource(Uri baseUri, IReadOnlyList<byte[]> keys, HttpMessageHandler? handler = null, TimeSpan? retryDelay = null)
    {
        this.baseUri = baseUri.AbsoluteUri.EndsWith('/') ? baseUri : new Uri(baseUri.AbsoluteUri + "/");
        this.keys = keys;
        this.retryDelay = retryDelay ?? TimeSpan.FromSeconds(3);
        http = handler is null ? new HttpClient() : new HttpClient(handler, disposeHandler: false);
        http.Timeout = TimeSpan.FromMinutes(10);
        http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("NetKitty", SafeVersion()));
    }

    public static SignedFeedSource ForNetKitty() => new(new Uri(UpdateChannel.BaseUrl), UpdateChannel.PinnedKeys());

    public Uri BaseUri => baseUri;

    /// The verified feed, as Velopack asks for it.
    public Task<VelopackAssetFeed> GetReleaseFeed(IVelopackLogger logger, string? appId, string? channel,
        Guid? stagingId = null, VelopackAsset? latestLocalRelease = null) => GetVerifiedFeed(channel);

    public async Task<VelopackAssetFeed> GetVerifiedFeed(string? channel = null, CancellationToken cancel = default)
    {
        var feedFile = UpdateChannel.FeedFile(channel);
        var (bytes, check) = await FetchAndCheck(feedFile, cancel);
        if (check != FeedCheck.Valid)
        {
            await Task.Delay(retryDelay, cancel);
            (bytes, check) = await FetchAndCheck(feedFile, cancel);
        }
        if (check != FeedCheck.Valid) throw new UpdateVerificationException(FeedSignature.Describe(check));

        VelopackAssetFeed feed;
        try
        {
            feed = VelopackAssetFeed.FromJson(Encoding.UTF8.GetString(bytes));
        }
        catch (Exception error)
        {
            throw new UpdateVerificationException($"The update feed can’t be read: {error.Message}");
        }
        var assets = feed.Assets ?? [];
        foreach (var asset in assets)
        {
            if (!SafeFileName().IsMatch(asset.FileName ?? ""))
                throw new UpdateVerificationException($"The update feed names a file it may not: {asset.FileName}");
        }
        lock (gate)
        {
            verified.Clear();
            foreach (var asset in assets) verified[asset.FileName] = asset;
        }
        return feed;
    }

    async Task<(byte[] Feed, FeedCheck Check)> FetchAndCheck(string feedFile, CancellationToken cancel)
    {
        var feed = await Get(feedFile, MaxFeedBytes, cancel)
            ?? throw new HttpRequestException($"{feedFile} is not on the server", null, HttpStatusCode.NotFound);
        var signature = await Get(feedFile + ".sig", 4096, cancel);
        var text = signature is null ? null : Encoding.ASCII.GetString(signature);
        return (feed, FeedSignature.Check(feed, text, keys));
    }

    /// A file's bytes, or null if the server says there is no such file.
    async Task<byte[]?> Get(string file, int limit, CancellationToken cancel)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(baseUri, file));
        request.Headers.CacheControl = new CacheControlHeaderValue { NoCache = true };
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancel);
        if (response.StatusCode == HttpStatusCode.NotFound) return null;
        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(cancel);
        using var buffer = new MemoryStream();
        var chunk = new byte[16384];
        int read;
        while ((read = await stream.ReadAsync(chunk, cancel)) > 0)
        {
            if (buffer.Length + read > limit) throw new UpdateVerificationException($"{file} is larger than it can be.");
            buffer.Write(chunk, 0, read);
        }
        return buffer.ToArray();
    }

    /// Downloads a package that the verified feed names, and checks its SHA-256.
    public async Task DownloadReleaseEntry(IVelopackLogger logger, VelopackAsset releaseEntry, string localFile,
        Action<int> progress, CancellationToken cancelToken = default)
    {
        VelopackAsset? known;
        lock (gate) verified.TryGetValue(releaseEntry.FileName ?? "", out known);
        if (known is null)
            throw new UpdateVerificationException($"{releaseEntry.FileName} is not in the verified update feed.");
        if (string.IsNullOrEmpty(known.SHA256) || !string.Equals(known.SHA256, releaseEntry.SHA256, StringComparison.OrdinalIgnoreCase))
            throw new UpdateVerificationException($"{releaseEntry.FileName} has no SHA-256 in the verified feed, or a different one.");

        var directory = Path.GetDirectoryName(Path.GetFullPath(localFile));
        if (directory is not null) Directory.CreateDirectory(directory);
        var partial = localFile + ".partial";
        try
        {
            using (var request = new HttpRequestMessage(HttpMethod.Get, new Uri(baseUri, known.FileName)))
            using (var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancelToken))
            {
                response.EnsureSuccessStatusCode();
                var total = known.Size > 0 ? known.Size : response.Content.Headers.ContentLength ?? 0;
                await using var source = await response.Content.ReadAsStreamAsync(cancelToken);
                await using var target = new FileStream(partial, FileMode.Create, FileAccess.Write, FileShare.None);
                using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                var chunk = new byte[81920];
                long written = 0;
                var reported = -1;
                int read;
                while ((read = await source.ReadAsync(chunk, cancelToken)) > 0)
                {
                    written += read;
                    if (known.Size > 0 && written > known.Size)
                        throw new UpdateVerificationException($"{known.FileName} is larger than the verified feed says.");
                    hash.AppendData(chunk, 0, read);
                    await target.WriteAsync(chunk.AsMemory(0, read), cancelToken);
                    var percent = total > 0 ? (int)Math.Min(100, written * 100 / total) : 0;
                    if (percent != reported) progress?.Invoke(reported = percent);
                }
                var actual = Convert.ToHexString(hash.GetHashAndReset());
                if (!string.Equals(actual, known.SHA256, StringComparison.OrdinalIgnoreCase))
                    throw new UpdateVerificationException($"{known.FileName} is not the package the verified feed names (SHA-256 differs).");
            }
            File.Move(partial, localFile, true);
            progress?.Invoke(100);
        }
        finally
        {
            try { File.Delete(partial); } catch { /* already moved, or nothing to remove */ }
        }
    }

    /// A plain file name: no folders, no `..`.
    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9._\-]*$")]
    private static partial Regex SafeFileName();

    static string SafeVersion() =>
        (typeof(SignedFeedSource).Assembly.GetName().Version ?? new Version(1, 0)).ToString(3);
}
