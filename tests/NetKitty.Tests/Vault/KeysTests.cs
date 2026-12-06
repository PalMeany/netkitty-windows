using NetKitty.Core.Ffi;
using NetKitty.Logic.Vault;
using Xunit;

namespace NetKitty.Tests.Vault;

public class KeysTests : IDisposable
{
    readonly VaultFixture f = new();
    public void Dispose() => f.Dispose();

    [Fact]
    public async Task GeneratesEachKeyType()
    {
        foreach (var type in new[] { SshKeyType.Ed25519, SshKeyType.EcdsaP384, SshKeyType.Rsa2048 })
        {
            var form = new NewKeyForm(f.Vault, importing: false, tokensSupported: false) { Label = type.Title(), Type = type };
            Assert.True(form.CanSave);
            var id = await form.Save();
            Assert.NotNull(id);
            var key = f.Vault.SshKey(id)!;
            var expected = type switch
            {
                SshKeyType.Ed25519 => "Type ED25519",
                SshKeyType.EcdsaP384 => "Type ECDSA P-384",
                _ => "Type RSA 2048",
            };
            Assert.Equal(expected, KeychainListing.KeyType(key));
        }
        Assert.Equal(3, f.Vault.SshKeys.Count);
    }

    [Fact]
    public async Task ImportsAPastedKeyOnceItReads()
    {
        // A key made here, exported as its own private text, comes back in as an import.
        var made = f.Vault.SshKey(f.Vault.GenerateKey("made"))!;
        var form = new NewKeyForm(f.Vault, importing: true, tokensSupported: false) { Label = "again" };
        Assert.False(form.CanSave);
        form.PrivateKey = "not a key";
        await form.Checking();
        Assert.True(form.StatusIsProblem);
        Assert.StartsWith("This is not a key NetKitty can read.", form.Status);
        form.PrivateKey = made.PrivateOpenssh;
        await form.Checking();
        Assert.NotNull(form.Facts);
        Assert.Equal(made.FingerprintSha256, form.Facts!.FingerprintSha256);
        Assert.Equal(PrivateKeyFormat.OpenSsh, form.Format);
        var id = await form.Save();
        Assert.Equal(made.FingerprintSha256, f.Vault.SshKey(id)!.FingerprintSha256);
        Assert.Equal("", form.PrivateKey); // forgotten once saved
    }

    [Theory]
    [InlineData("\r")]   // what a WinUI multi-line TextBox hands back
    [InlineData("\r\n")] // a file saved on Windows
    public async Task ReadsAndImportsAKeyWithWindowsLineEnds(string lineEnd)
    {
        var made = f.Vault.SshKey(f.Vault.GenerateKey("made"))!;
        var form = new NewKeyForm(f.Vault, importing: true, tokensSupported: false) { Label = "pasted" };
        form.PrivateKey = made.PrivateOpenssh.Replace("\n", lineEnd);
        await form.Checking();
        Assert.NotNull(form.Facts);
        Assert.False(form.StatusIsProblem);
        var id = await form.Save();
        Assert.Equal(made.FingerprintSha256, f.Vault.SshKey(id)!.FingerprintSha256);
    }

    [Theory]
    [InlineData("a\rb\r", "a\nb\n")]
    [InlineData("a\r\nb", "a\nb")]
    [InlineData("a\nb", "a\nb")]
    public void LineEndsBecomeUnix(string text, string expected) => Assert.Equal(expected, LineEnds.Unix(text));

    [Theory]
    [InlineData("-----BEGIN OPENSSH PRIVATE KEY-----\nabc", PrivateKeyFormat.OpenSsh)]
    [InlineData("-----BEGIN RSA PRIVATE KEY-----\nabc", PrivateKeyFormat.Pkcs1)]
    [InlineData("-----BEGIN ENCRYPTED PRIVATE KEY-----\r\nabc", PrivateKeyFormat.Pkcs8)]
    [InlineData("-----BEGIN EC PRIVATE KEY-----", PrivateKeyFormat.Sec1)]
    [InlineData("PuTTY-User-Key-File-3: ssh-ed25519", PrivateKeyFormat.Putty)]
    [InlineData("hello", PrivateKeyFormat.Unknown)]
    public void DetectsKeyFormats(string text, PrivateKeyFormat format) => Assert.Equal(format, PrivateKeyFormats.Detect(text));

    [Fact]
    public void ReadsTheRsaSizeFromThePublicKey()
    {
        var id = f.Vault.GenerateKeyAsync("rsa", SshKeyType.Rsa3072).GetAwaiter().GetResult();
        Assert.Equal(3072, KeyDescription.RsaBits(f.Vault.SshKey(id)!.PublicOpenssh));
    }

    [Fact]
    public void CertificateSummaryWordsValidity()
    {
        var facts = new SshCertificateFacts("ssh-ed25519-cert-v01@openssh.com", true, "deploy-key", 7, ["deploy", "root"],
            0, 1_800_000_000, "SHA256:key", "SHA256:ca");
        var summary = new CertificateSummary(facts, DateTimeOffset.FromUnixTimeSeconds(1_700_000_000));
        Assert.Equal(CertificateSummary.CertState.Valid, summary.State);
        Assert.Equal("deploy, root", summary.Principals);
        Assert.Equal("ED25519 user certificate", summary.TypeName);
        Assert.Equal("Until X", summary.Validity(_ => "X"));
        Assert.Null(summary.Warning());
        var expired = new CertificateSummary(facts, DateTimeOffset.FromUnixTimeSeconds(1_900_000_000));
        Assert.StartsWith("Expired on X.", expired.Warning(_ => "X"));
        var host = new CertificateSummary(facts with { IsUserCertificate = false });
        Assert.Equal("This is a host certificate. Only user certificates sign in.", host.Warning());
    }

    [Fact]
    public void KeychainListingSearchesAndWords()
    {
        var id = f.Vault.GenerateKey("laptop");
        var identity = f.Identity("deploy", "Deploy");
        Assert.Single(KeychainListing.Keys(f.Vault.SshKeys, "ed25519 lap"));
        Assert.Empty(KeychainListing.Keys(f.Vault.SshKeys, "rsa"));
        Assert.Equal("deploy · key laptop", KeychainListing.IdentitySubtitle(identity with { SshKeyId = id }, "laptop"));
        Assert.Equal("deploy · asks when connecting", KeychainListing.IdentitySubtitle(identity, null));
        f.Host("web", identityId: identity.Id);
        Assert.Equal(1, KeychainListing.HostCount(identity.Id!, f.Vault));
        Assert.Equal("SHA256:abcdefghijkl…", KeychainListing.ShortFingerprint("SHA256:abcdefghijklmnopqrstu"));
    }
}
