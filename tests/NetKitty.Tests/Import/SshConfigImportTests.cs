using NetKitty.Core.Ffi;
using NetKitty.Logic.Import;
using NetKitty.Logic.Vault;
using NetKitty.Tests.Vault;
using Xunit;

namespace NetKitty.Tests.Import;

public class SshConfigImportTests : IDisposable
{
    readonly VaultFixture f = new();
    public void Dispose() => f.Dispose();

    const string Config = """
        Host bastion
          HostName 203.0.113.1
          User ops
          IdentityFile ~/.ssh/work_key

        Host web
          HostName 10.0.0.5
          Port 2222
          User deploy
          ProxyJump bastion
          LocalForward 8080 localhost:80
          ForwardAgent yes

        Host db
          HostName 10.0.0.6
          User postgres
        """;

    [Fact]
    public async Task ImportsHostsJumpHostsKeysAndForwards()
    {
        var key = f.Vault.SshKey(f.Vault.GenerateKey("source"))!;
        var files = new Dictionary<string, string> { [Path.Combine("HOME", "work_key")] = key.PrivateOpenssh };
        var read = new List<string>();
        Task<string> Read(string path)
        {
            read.Add(path);
            return files.TryGetValue(path, out var text) ? Task.FromResult(text) : throw new FileNotFoundException("missing");
        }
        f.Vault.Delete(key.Id!);

        var parse = NetkittyFfiMethods.ParseSshConfig(Config.Replace("~/.ssh/work_key", "~/work_key"));
        var importer = new SshConfigImporter(f.Vault, "HOME", "me", Read);
        var review = new SshConfigReview(parse, importer.SavedHosts(), "me");
        Assert.Equal("3 hosts.", review.Headline);
        review.ChooseAll(false);
        review.Toggle("web");
        Assert.Equal(["bastion"], review.NeededAsJumps);
        Assert.Equal(["bastion", "web"], review.Plan.Steps.Select(s => s.Id));

        var report = await importer.Run(review.Plan);
        Assert.Equal("Imported 2 hosts.", report.Headline);
        Assert.Equal(["work_key"], report.KeysImported);
        var web = f.Vault.Hosts.Single(h => h.Label == "web");
        var bastion = f.Vault.Hosts.Single(h => h.Label == "bastion");
        Assert.Equal([bastion.Id!], web.JumpHostIds);
        Assert.True(web.AgentForwarding);
        Assert.Equal((ushort)2222, web.Port);
        Assert.Equal("deploy", f.Vault.ResolvedIdentity(web)!.Username);
        Assert.NotNull(f.Vault.Identity(bastion.IdentityId)!.SshKeyId);
        Assert.Contains(f.Vault.Forwards, r => r.HostId == web.Id && r.BindPort == 8080 && r.DestPort == 80);
        // Only the key the config names, and its certificate, were read.
        Assert.Equal([Path.Combine("HOME", "work_key"), Path.Combine("HOME", "work_key") + "-cert.pub"], read);

        // Run again: everything is already there.
        var again = new SshConfigReview(parse, importer.SavedHosts(), "me");
        Assert.Equal("3 hosts, 2 already in your vault.", again.Headline);
        Assert.Equal(["db"], again.Chosen);
    }

    [Fact]
    public async Task WithoutKeysNoFileIsRead()
    {
        var parse = NetkittyFfiMethods.ParseSshConfig(Config);
        var importer = new SshConfigImporter(f.Vault, "HOME", "me", _ => throw new InvalidOperationException("read"), importKeys: false);
        var review = new SshConfigReview(parse, importer.SavedHosts(), "me");
        var report = await importer.Run(review.Plan);
        Assert.Empty(report.Problems);
        Assert.Equal(3, f.Vault.Hosts.Count);
    }

    [Fact]
    public void Words()
    {
        Assert.Equal("deploy@[2001:db8::1]:2222", SshConfigText.Target("deploy", "2001:db8::1", 2222));
        Assert.Equal("SOCKS 1080", SshConfigText.Forward(new SshConfigForward("dynamic", "127.0.0.1", 1080, null, null)));
        Assert.Equal("Remote 0.0.0.0:9000 → localhost:3000", SshConfigText.Forward(new SshConfigForward("remote", "0.0.0.0", 9000, "localhost", 3000)));
        Assert.Equal("id_ed25519, work.pem", SshConfigText.Keys(["~/.ssh/id_ed25519", @"C:\keys\work.pem"]));
        Assert.Equal(Path.Combine("H", ".ssh", "id_rsa"), ChosenFile.Expand("id_rsa", "H"));
        Assert.Equal(Path.Combine("H", "k"), ChosenFile.Expand("\"~/k\"", "H"));
    }
}
