using NetKitty.Core.Ffi;
using NetKitty.Logic.Vault;
using Xunit;

namespace NetKitty.Tests.Vault;

public class EditorTests : IDisposable
{
    readonly VaultFixture f = new();
    public void Dispose() => f.Dispose();

    static readonly TimeSpan Short = TimeSpan.FromMilliseconds(20);

    static async Task Until(Func<bool> condition)
    {
        for (var i = 0; i < 200 && !condition(); i++) await Task.Delay(10);
        Assert.True(condition());
    }

    [Fact]
    public async Task ANewHostSavesItselfOnceItHasAnAddress()
    {
        var editor = new HostEditor(f.Vault, Drafts.Host(), delay: Short);
        HostRecord? saved = null;
        editor.Saved += h => saved = h;
        editor.Label = "web";
        await Task.Delay(80);
        Assert.Empty(f.Vault.Hosts); // no address yet: it waits
        editor.Address = " 192.0.2.4 ";
        await Until(() => saved is not null);
        Assert.Equal("192.0.2.4", f.Vault.Hosts.Single().Address);
        Assert.False(editor.IsNew);
        Assert.Equal("Host Details", editor.Title);
    }

    [Fact]
    public async Task ChangesAreDebouncedIntoOneSave()
    {
        var host = f.Host("web");
        var saves = 0;
        f.Vault.OnLocalChange = () => saves++;
        var editor = new HostEditor(f.Vault, host, delay: TimeSpan.FromMilliseconds(60));
        editor.Label = "w";
        editor.Label = "we";
        editor.Label = "web-1";
        Assert.True(editor.IsSavePending);
        await Until(() => !editor.IsSavePending);
        Assert.Equal(1, saves);
        Assert.Equal("web-1", f.Vault.Host(host.Id)!.Label);
    }

    [Fact]
    public void FlushSavesNowAndUnchangedSavesNothing()
    {
        var host = f.Host("web");
        var saves = 0;
        f.Vault.OnLocalChange = () => saves++;
        var editor = new HostEditor(f.Vault, host);
        editor.Flush();
        Assert.Equal(0, saves);
        editor.PortText = "2222";
        editor.Flush();
        Assert.Equal(2222, f.Vault.Host(host.Id)!.Port);
        Assert.Equal(1, saves);
    }

    [Fact]
    public void ABadPortWaitsAndAnEmptyLabelBecomesTheAddress()
    {
        var editor = new HostEditor(f.Vault, Drafts.Host());
        editor.Address = "192.0.2.7";
        editor.PortText = "99999";
        editor.Flush();
        Assert.Empty(f.Vault.Hosts);
        editor.PortText = "22";
        editor.Flush();
        Assert.Equal("192.0.2.7", f.Vault.Hosts.Single().Label);
    }

    [Fact]
    public void ARemovedHostStaysRemovedWhenTheInspectorCloses()
    {
        var editor = new HostEditor(f.Vault, Drafts.Host());
        editor.Address = "10.255.255.1";
        editor.Label = "to-delete";
        editor.Flush();
        Assert.Single(f.Vault.Hosts);
        Assert.True(editor.Remove());
        editor.Leave();   // the inspector closes
        editor.Flush();
        Assert.Empty(f.Vault.Hosts);
    }

    [Fact]
    public void LeavingTheHostKeepsTheUsernameTyped()
    {
        // Typed, no Return, then the inspector closes: as on the Mac, it becomes an identity.
        var editor = new HostEditor(f.Vault, Drafts.Host());
        editor.Address = "127.0.0.1";
        editor.Label = "sshd";
        editor.Username = "user";
        editor.Leave();
        var identity = f.Vault.Identities.Single();
        Assert.Equal("user", identity.Username);
        Assert.Equal(identity.Id, f.Vault.Hosts.Single().IdentityId);
    }

    [Fact]
    public void CredentialsBecomeAnIdentityOnlyWhenCommitted()
    {
        var editor = new HostEditor(f.Vault, Drafts.Host());
        editor.Address = "192.0.2.8";
        editor.Label = "db";
        editor.Username = "postgres";
        editor.Flush();
        Assert.Empty(f.Vault.Identities);
        Assert.True(editor.CanConnect);
        editor.Password = "secret";
        editor.CommitCredentials();
        var identity = f.Vault.Identities.Single();
        Assert.Equal("postgres@db", identity.Label);
        Assert.Equal("secret", identity.Password);
        Assert.Equal(identity.Id, f.Vault.Hosts.Single().IdentityId);
        Assert.Equal("", editor.Username);
        Assert.Equal("", editor.Password);
    }

    [Fact]
    public void PickingAKeyCommitsTheCredentials()
    {
        var keyId = f.Vault.GenerateKey("laptop");
        var host = f.Host("web");
        var editor = new HostEditor(f.Vault, host) { Username = "deploy" };
        editor.KeyId = keyId;
        var identity = f.Vault.Identity(f.Vault.Host(host.Id)!.IdentityId)!;
        Assert.Equal(keyId, identity.SshKeyId);
        Assert.Equal("key “laptop”", editor.IdentityKind(identity));
    }

    [Fact]
    public void ConnectSavesThenAsks()
    {
        var root = f.Identity("root");
        var editor = new HostEditor(f.Vault, Drafts.Host() with { IdentityId = root.Id });
        HostRecord? asked = null;
        editor.ConnectRequested += h => asked = h;
        Assert.False(editor.Connect());
        editor.Address = "192.0.2.9";
        Assert.True(editor.Connect());
        Assert.Equal(f.Vault.Hosts.Single().Id, asked?.Id);
    }

    [Fact]
    public void ADraftFromTheOmniboxConnectsOnceSaved()
    {
        var editor = new HostEditor(f.Vault, Drafts.Host() with { Address = "192.0.2.10", Label = "x" }, "me", connectWhenSaved: true);
        var asks = 0;
        editor.ConnectRequested += _ => asks++;
        editor.CommitCredentials();
        editor.Label = "y";
        editor.Flush();
        Assert.Equal(1, asks);
    }

    [Fact]
    public void ShowMoreFieldsGoToTheRecord()
    {
        var jump = f.Host("bastion", identityId: f.Identity("ops").Id);
        var editor = new HostEditor(f.Vault, f.Host("web"));
        editor.AgentForwarding = true;
        editor.KeepaliveText = "30";
        editor.AddJump(jump.Id!);
        editor.Proxy = new ProxyForm().Choose(ProxyKind.Socks5) with { Host = "proxy.lan" };
        editor.AddEnvRow();
        editor.UpdateEnvRow(editor.EnvRows[0].Id, "LANG", "C.UTF-8");
        editor.AddEnvRow();
        editor.UpdateEnvRow(editor.EnvRows[1].Id, "1BAD", "x");
        editor.Charset = "KOI8-R";
        editor.Backspace = BackspaceMode.ControlH;
        editor.TerminalThemeId = "nord";
        editor.SessionLogging = false;
        editor.AddTag("nginx");
        editor.Flush();
        var saved = f.Vault.Host(editor.ItemId)!;
        Assert.True(saved.AgentForwarding);
        Assert.Equal(30u, saved.KeepaliveSecs);
        Assert.Equal([jump.Id!], saved.JumpHostIds);
        Assert.Equal(new HostProxyRecord("socks5", "proxy.lan", 1080), saved.Proxy! with { ExtraJson = "" });
        Assert.Equal(["LANG"], saved.Env.Select(e => e.Name));
        Assert.Equal("KOI8-R", saved.Charset);
        Assert.Equal("ctrl_h", saved.Backspace);
        Assert.Equal("nord", saved.TerminalThemeId());
        Assert.False(saved.SessionLogging());
        Assert.Equal(["nginx"], saved.Tags);
        Assert.True(editor.Route.Problem is null);
        Assert.Equal(["bastion"], editor.Route.Hops.Select(h => h.Label));
    }

    [Fact]
    public void TelnetKeepsItsOwnPort()
    {
        var editor = new HostEditor(f.Vault, f.Host("switch"));
        editor.Protocol = HostProtocol.Telnet;
        editor.TelnetPortText = "2323";
        editor.Flush();
        var saved = f.Vault.Host(editor.ItemId)!;
        Assert.Equal("telnet", saved.Protocol);
        Assert.Equal((ushort)2323, saved.TelnetPort);
        Assert.True(editor.CanConnect); // telnet needs no user
    }

    [Fact]
    public void AReadOnlyHostIsNeverSaved()
    {
        var host = f.Host("web") with { ReadOnly = true };
        var editor = new HostEditor(f.Vault, host);
        editor.Label = "changed";
        editor.Flush();
        Assert.Equal("web", f.Vault.Hosts.Single().Label);
    }

    [Fact]
    public void GroupIdentityAndKeyEditorsSave()
    {
        var group = new GroupEditor(f.Vault, Drafts.Group()) { Name = "  Prod " };
        group.Flush();
        Assert.Equal("Prod", f.Vault.Groups.Single().Name);
        var child = f.Group("Child", group.ItemId);
        Assert.DoesNotContain(new GroupEditor(f.Vault, f.Vault.Group(group.ItemId)!).ParentChoices, g => g.Id == child.Id);

        var identity = new IdentityEditor(f.Vault, Drafts.Identity()) { Label = "deploy" };
        identity.Flush();
        Assert.Empty(f.Vault.Identities); // no username yet
        identity.Username = "deploy";
        identity.Flush();
        Assert.Equal("No host uses this identity yet.", identity.UsageText);

        var keyId = f.Vault.GenerateKey("old");
        var key = new KeyEditor(f.Vault, f.Vault.SshKey(keyId)!) { Label = "new" };
        key.Flush();
        Assert.Equal("new", f.Vault.SshKey(keyId)!.Label);
        Assert.Equal("ED25519", key.TypeText);
    }

    [Fact]
    public void RemoveDeletesTheItem()
    {
        var editor = new HostEditor(f.Vault, f.Host("web"));
        Assert.True(editor.Remove());
        Assert.Empty(f.Vault.Hosts);
    }

    [Fact]
    public void DuplicateMakesACopy()
    {
        var editor = new HostEditor(f.Vault, f.Host("web"));
        var copy = editor.Duplicate();
        Assert.Equal("web copy", copy?.Label);
        Assert.Equal(2, f.Vault.Hosts.Count);
    }
}
