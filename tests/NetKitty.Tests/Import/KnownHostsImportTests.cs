using NetKitty.Logic.Vault;
using NetKitty.Tests.Vault;
using Xunit;

namespace NetKitty.Tests.Import;

public class KnownHostsImportTests : IDisposable
{
    readonly VaultFixture f = new();
    public void Dispose() => f.Dispose();

    [Fact]
    public void ReviewsAndImportsChosenKeys()
    {
        var a = f.Vault.SshKey(f.Vault.GenerateKey("a"))!.PublicOpenssh.Split(' ');
        var b = f.Vault.SshKey(f.Vault.GenerateKey("b"))!.PublicOpenssh.Split(' ');
        var file = $"one.example.com {a[0]} {a[1]}\n[two.example.com]:2222 {b[0]} {b[1]}\nbroken line\n";
        var review = new KnownHostsReview(f.Vault.ParseKnownHosts(file), f.Vault.KnownHosts);
        Assert.Equal("2 keys for 2 hosts. 1 line left out.", review.Headline);
        Assert.True(review.AllChosen);
        Assert.Equal("[two.example.com]:2222", review.Rows[1].Title);
        review.Toggle(review.Rows[1].Id);
        var summary = new KnownHostsImportSummary(f.Vault.ImportKnownHosts(review.ChosenEntries));
        Assert.Equal("Imported 1 key. NetKitty now trusts them on all your devices.", summary.Headline);
        Assert.Single(f.Vault.KnownHosts);

        // The same key is now trusted; another key for that host is a conflict.
        var again = new KnownHostsReview(f.Vault.ParseKnownHosts($"one.example.com {a[0]} {a[1]}\none.example.com {b[0]} {b[1]}"), f.Vault.KnownHosts);
        Assert.Equal(KnownHostsReview.RowStatus.Trusted, again.Rows[0].Status);
        Assert.Equal(KnownHostsReview.RowStatus.Conflict, again.Rows[1].Status);
        Assert.Empty(again.Chosen);
    }
}
