using System.Text;
using NetKitty.Logic.Updates;
using Velopack;
using Velopack.Locators;
using Velopack.Logging;
using Xunit;

namespace NetKitty.Tests.Updates;

public class SignedFeedSourceTests : IDisposable
{
    readonly string folder = Path.Combine(Path.GetTempPath(), "nk-updates-" + Guid.NewGuid().ToString("N"));
    static readonly IVelopackLogger Log = NullVelopackLogger.Instance;

    public SignedFeedSourceTests() => Directory.CreateDirectory(folder);
    public void Dispose() => Directory.Delete(folder, true);

    [Fact]
    public async Task AVerifiedFeedIsHandedToVelopack()
    {
        var key = new TestKey();
        var server = Feeds.Serve(key, ("1.0.0", Feeds.Package("one")), ("1.0.1", Feeds.Package("two")));
        var feed = await Feeds.Source(server, key.Public).GetReleaseFeed(Log, "NetKitty.App", "win");
        Assert.Equal(["1.0.0", "1.0.1"], feed.Assets.Select(a => a.Version.ToString()));
        Assert.Contains(Feeds.Dir + "releases.win.json.sig", server.Requests);
    }

    [Fact]
    public async Task ATamperedFeedIsRefused()
    {
        var key = new TestKey();
        var server = Feeds.Serve(key, ("1.0.1", Feeds.Package("two")));
        var evil = Feeds.Package("evil");
        server.Files[Feeds.Dir + "releases.win.json"] = Feeds.Json(("1.0.1", evil));
        var error = await Assert.ThrowsAsync<UpdateVerificationException>(() =>
            Feeds.Source(server, key.Public).GetReleaseFeed(Log, "NetKitty.App", "win"));
        Assert.Contains("signature", error.Message);
    }

    [Fact]
    public async Task AFeedSignedWithAnotherKeyIsRefused()
    {
        var pinned = new TestKey();
        var attacker = new TestKey();
        var server = Feeds.Serve(attacker, ("1.0.1", Feeds.Package("two")));
        await Assert.ThrowsAsync<UpdateVerificationException>(() =>
            Feeds.Source(server, pinned.Public).GetReleaseFeed(Log, "NetKitty.App", "win"));
    }

    [Fact]
    public async Task AFeedWithoutASignatureIsRefused()
    {
        var key = new TestKey();
        var server = Feeds.Serve(key, ("1.0.1", Feeds.Package("two")));
        server.Files.Remove(Feeds.Dir + "releases.win.json.sig");
        var error = await Assert.ThrowsAsync<UpdateVerificationException>(() =>
            Feeds.Source(server, key.Public).GetReleaseFeed(Log, "NetKitty.App", "win"));
        Assert.Contains("not signed", error.Message);
    }

    /// A check that falls between a publish's two renames sees the new feed with the old
    /// signature. One more fetch gets the pair right.
    [Fact]
    public async Task AFeedCaughtMidPublishIsFetchedAgain()
    {
        var key = new TestKey();
        var server = Feeds.Serve(key, ("1.0.0", Feeds.Package("one")));
        var published = Feeds.Serve(key, ("1.0.0", Feeds.Package("one")), ("1.0.1", Feeds.Package("two")));
        server.Files[Feeds.Dir + "releases.win.json"] = published.Files[Feeds.Dir + "releases.win.json"];
        var fetches = 0;
        server.BeforeRequest = path =>
        {
            if (path.EndsWith(".sig") && ++fetches == 2)
                server.Files[path] = published.Files[path];
        };
        var feed = await Feeds.Source(server, key.Public).GetReleaseFeed(Log, "NetKitty.App", "win");
        Assert.Equal(2, feed.Assets.Length);
    }

    [Fact]
    public async Task APackageIsDownloadedAndItsHashChecked()
    {
        var key = new TestKey();
        var package = Feeds.Package("the real package");
        var server = Feeds.Serve(key, ("1.0.1", package));
        var source = Feeds.Source(server, key.Public);
        var feed = await source.GetReleaseFeed(Log, "NetKitty.App", "win");
        var target = Path.Combine(folder, "p.nupkg");
        var seen = new List<int>();
        await source.DownloadReleaseEntry(Log, feed.Assets[0], target, seen.Add);
        Assert.Equal(package, File.ReadAllBytes(target));
        Assert.Equal(100, seen[^1]);
    }

    [Fact]
    public async Task APackageThatIsNotTheOneTheFeedNamesIsRefused()
    {
        var key = new TestKey();
        var server = Feeds.Serve(key, ("1.0.1", Feeds.Package("the real package")));
        server.Files[Feeds.Dir + "NetKitty.App-1.0.1-full.nupkg"] = Feeds.Package("the evil package");
        var source = Feeds.Source(server, key.Public);
        var feed = await source.GetReleaseFeed(Log, "NetKitty.App", "win");
        var target = Path.Combine(folder, "p.nupkg");
        await Assert.ThrowsAsync<UpdateVerificationException>(() => source.DownloadReleaseEntry(Log, feed.Assets[0], target, _ => { }));
        Assert.False(File.Exists(target));
        Assert.Empty(Directory.GetFiles(folder));
    }

    [Fact]
    public async Task OnlyPackagesOfTheVerifiedFeedAreDownloaded()
    {
        var key = new TestKey();
        var server = Feeds.Serve(key, ("1.0.1", Feeds.Package("two")));
        var source = Feeds.Source(server, key.Public);
        var stranger = new VelopackAsset { PackageId = "NetKitty.App", FileName = "NetKitty.App-1.0.1-full.nupkg", SHA256 = "00", Version = SemanticVersion.Parse("1.0.1") };
        // No feed verified yet.
        await Assert.ThrowsAsync<UpdateVerificationException>(() => source.DownloadReleaseEntry(Log, stranger, Path.Combine(folder, "x"), _ => { }));
        await source.GetReleaseFeed(Log, "NetKitty.App", "win");
        // The name is known but the hash is not the feed's.
        await Assert.ThrowsAsync<UpdateVerificationException>(() => source.DownloadReleaseEntry(Log, stranger, Path.Combine(folder, "x"), _ => { }));
    }

    [Fact]
    public async Task AFeedNamingAPathIsRefused()
    {
        var key = new TestKey();
        var server = new FakeServer();
        var feed = Encoding.UTF8.GetBytes("""{"Assets":[{"PackageId":"NetKitty.App","Version":"1.0.1","Type":"Full","FileName":"../../etc/passwd","SHA256":"00","Size":1}]}""");
        server.Files[Feeds.Dir + "releases.win.json"] = feed;
        server.Files[Feeds.Dir + "releases.win.json.sig"] = Encoding.ASCII.GetBytes(key.Sign(feed));
        await Assert.ThrowsAsync<UpdateVerificationException>(() =>
            Feeds.Source(server, key.Public).GetReleaseFeed(Log, "NetKitty.App", "win"));
    }

    /// Velopack's own UpdateManager on our source: it finds 1.0.1 for an installed 1.0.0 and
    /// downloads it through the hash check.
    [Fact]
    public async Task VelopackFindsAndDownloadsTheNewerRelease()
    {
        var key = new TestKey();
        var package = Feeds.Package("1.0.1 package");
        var server = Feeds.Serve(key, ("1.0.0", Feeds.Package("1.0.0 package")), ("1.0.1", package));
        var packages = Path.Combine(folder, "packages");
        Directory.CreateDirectory(packages);
        var locator = new TestVelopackLocator("NetKitty.App", "1.0.0", packages, Log);
        var manager = new UpdateManager(Feeds.Source(server, key.Public), new UpdateOptions { ExplicitChannel = "win" }, locator);
        var updater = new VelopackUpdater(manager);

        var update = await updater.CheckAsync();
        Assert.NotNull(update);
        Assert.Equal("1.0.1", update.Version);
        await updater.DownloadAsync(update, _ => { });
        Assert.Contains(Directory.GetFiles(packages), f => File.ReadAllBytes(f).SequenceEqual(package));
    }

    [Fact]
    public async Task VelopackGetsNothingFromATamperedFeed()
    {
        var key = new TestKey();
        var server = Feeds.Serve(new TestKey(), ("1.0.1", Feeds.Package("two")));
        var locator = new TestVelopackLocator("NetKitty.App", "1.0.0", folder, Log);
        var updater = new VelopackUpdater(new UpdateManager(Feeds.Source(server, key.Public), new UpdateOptions { ExplicitChannel = "win" }, locator));
        await Assert.ThrowsAsync<UpdateVerificationException>(() => updater.CheckAsync());
    }

    [Fact]
    public async Task APortableCopyOnlyHearsOfNewerReleases()
    {
        var key = new TestKey();
        var server = Feeds.Serve(key, ("1.0.0", Feeds.Package("one")), ("1.0.1", Feeds.Package("two")));
        var older = new FeedOnlyUpdater(Feeds.Source(server, key.Public), "1.0.0");
        Assert.Equal("1.0.1", (await older.CheckAsync())?.Version);
        var current = new FeedOnlyUpdater(Feeds.Source(server, key.Public), "1.0.1");
        Assert.Null(await current.CheckAsync());
        var unknown = new FeedOnlyUpdater(Feeds.Source(server, key.Public), "dev");
        Assert.Null(await unknown.CheckAsync());
    }
}
