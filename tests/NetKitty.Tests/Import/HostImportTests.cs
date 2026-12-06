using System.Text;
using NetKitty.Logic.Import;
using NetKitty.Tests.Vault;
using Xunit;

namespace NetKitty.Tests.Import;

public class HostImportTests : IDisposable
{
    readonly VaultFixture f = new();
    public void Dispose() => f.Dispose();

    const string Reg = """
        Windows Registry Editor Version 5.00

        [HKEY_CURRENT_USER\Software\SimonTatham\PuTTY\Sessions]

        [HKEY_CURRENT_USER\Software\SimonTatham\PuTTY\Sessions\Default%20Settings]
        "HostName"=""

        [HKEY_CURRENT_USER\Software\SimonTatham\PuTTY\Sessions\My%20Server]
        "HostName"="admin@web.example.com"
        "PortNumber"=dword:00000016
        "Protocol"="ssh"
        "PublicKeyFile"="C:\\Users\\me\\key.ppk"
        "AgentFwd"=dword:00000001
        "ProxyMethod"=dword:00000002
        "ProxyHost"="proxy.lan"
        "ProxyPort"=dword:00000438
        "ProxyUsername"="p"

        [HKEY_CURRENT_USER\Software\SimonTatham\PuTTY\Sessions\switch]
        "HostName"="10.0.0.2"
        "Protocol"="telnet"

        [HKEY_CURRENT_USER\Software\SimonTatham\PuTTY\Sessions\com]
        "Protocol"="serial"
        "SerialLine"="COM3"
        "SerialSpeed"=dword:00002580

        [HKEY_CURRENT_USER\Software\SimonTatham\PuTTY\Sessions\empty]
        "Protocol"="ssh"
        """;

    [Fact]
    public void ReadsAPuttyRegExportInUtf16()
    {
        var data = Encoding.Unicode.GetPreamble().Concat(Encoding.Unicode.GetBytes(Reg)).ToArray();
        var parse = HostImportSource.Putty.Parse(data);
        Assert.Equal(1, parse.Skipped); // "empty" has no host name; Default Settings is not counted
        var server = parse.Hosts.Single(h => h.Label == "My Server");
        Assert.Equal(("admin", "web.example.com", (ushort)22), (server.Username, server.Address, server.Port));
        Assert.True(server.AgentForwarding);
        Assert.Equal(@"C:\Users\me\key.ppk", server.KeyFile);
        Assert.Equal(("socks5", "proxy.lan", (ushort)1080, "p"), (server.Proxy!.Kind, server.Proxy.Host, server.Proxy.Port, server.Proxy.Username));
        Assert.Equal(ImportProtocol.Telnet, parse.Hosts.Single(h => h.Label == "switch").Protocol);
        var com = parse.Hosts.Single(h => h.Label == "com");
        Assert.Equal((ImportProtocol.Serial, "COM3", 9600u), (com.Protocol, com.Address, com.BaudRate));
    }

    sealed class FakeRegistry(params PuttySession[] sessions) : IPuttySessionStore
    {
        public IReadOnlyList<PuttySession> ReadSessions() => sessions;
    }

    [Fact]
    public void ImportsPuttySessionsFromTheRegistryIntoTheVault()
    {
        var flow = new HostImportFlow();
        var registry = new FakeRegistry(
            new PuttySession("web", new Dictionary<string, string> { ["HostName"] = "web.example.com", ["UserName"] = "deploy", ["PortNumber"] = "22" }),
            new PuttySession("rdp", new Dictionary<string, string> { ["HostName"] = "pc", ["Protocol"] = "raw", ["PortNumber"] = "3389" }));
        flow.LoadPuttySessions(registry, HostImportKey.Existing(f.Vault));
        Assert.Equal(HostImportFlow.Step.Review, flow.Current);
        Assert.Equal("2 hosts found.", flow.Plan!.Summary);
        Assert.Single(flow.Plan.Selected); // raw starts unticked
        flow.ImportSelected(f.Vault, null);
        Assert.Equal("Imported 1 host and 1 identity.", flow.Result!.Summary);
        var host = f.Vault.Hosts.Single();
        Assert.Equal("deploy", f.Vault.ResolvedIdentity(host)!.Username);
        Assert.StartsWith("Imported from PuTTY.", host.Notes);

        flow.StartOver();
        flow.LoadPuttySessions(registry, HostImportKey.Existing(f.Vault));
        Assert.Equal("Already in your vault.", flow.Plan!.Candidates[0].Note);
        flow.LoadPuttySessions(new FakeRegistry(), HostImportKey.Existing(f.Vault));
        Assert.Equal("PuTTY has no saved sessions on this PC.", flow.Error);
    }

    [Fact]
    public void ReadsMobaXtermWithFolders()
    {
        var text = """
            [Bookmarks]
            SubRep=
            ImgNum=42
            box=#109#0%box.lan%2200%root%%-1%-1%%%22%%0%0%0%_ProfileDir_\keys\id_rsa%%-1%0%0%0%%1080%%0%0%1#MobaFont%10%0%0%-1%15%236,236,236%30,30,30%180,180,192%0%-1%0%%xterm%-1%-1%_Std_Colors_0_%80%24%0%1%-1%<none>%%0%0%-1#0# #-1

            [Bookmarks_1]
            SubRep=Prod\Web
            ImgNum=41
            web=#109#0%web.example.com%22%deploy%#
            desk=#91#4%desk.lan%3389%%#
            """;
        var parse = HostImportSource.MobaXterm.Parse(Encoding.UTF8.GetBytes(text));
        var box = parse.Hosts.Single(h => h.Label == "box");
        Assert.Equal((ushort)2200, box.Port);
        Assert.Equal(@"_ProfileDir_\keys\id_rsa", box.KeyFile);
        var web = parse.Hosts.Single(h => h.Label == "web");
        Assert.Equal(["Prod", "Web"], web.GroupPath);
        Assert.Equal(ImportProtocol.Rdp, parse.Hosts.Single(h => h.Label == "desk").Protocol);
    }

    [Fact]
    public void ReadsSecureCrtXmlAndRefusesEntities()
    {
        var xml = """
            <?xml version="1.0" encoding="UTF-8"?>
            <VanDyke version="3.0"><key name="Sessions">
              <key name="Default"><string name="Hostname"></string></key>
              <key name="Production"><key name="web-1">
                <string name="Hostname">10.0.0.1</string><dword name="[SSH2] Port">2222</dword>
                <string name="Username">ops</string><string name="Identity Filename V2">C:\keys\id::rawkey</string>
              </key></key>
            </key></VanDyke>
            """;
        var parse = HostImportSource.SecureCrt.Parse(Encoding.UTF8.GetBytes(xml));
        var host = parse.Hosts.Single();
        Assert.Equal(("web-1", "10.0.0.1", (ushort)2222, "ops"), (host.Label, host.Address, host.Port, host.Username));
        Assert.Equal(["Production"], host.GroupPath);
        Assert.Equal(@"C:\keys\id", host.KeyFile);
        var evil = """<?xml version="1.0"?><!DOCTYPE x [<!ENTITY e SYSTEM "file:///etc/passwd">]><VanDyke><key name="Sessions"/></VanDyke>""";
        Assert.Throws<HostImportException>(() => HostImportSource.SecureCrt.Parse(Encoding.UTF8.GetBytes(evil)));
    }

    [Fact]
    public void ReadsCsvWithAHeaderGroupsAndTags()
    {
        var csv = "Name;Host;User;Folder;Tags\r\nweb;root@web.example.com:2200;;Prod/Web;nginx|web\r\n\"db, main\";db.lan;postgres;Prod;\r\nnot a host;has spaces here;;;\r\n";
        var parse = CsvHostImport.Parse(csv);
        Assert.Equal(1, parse.Skipped);
        var web = parse.Hosts[0];
        Assert.Equal(("root", "web.example.com", (ushort)2200), (web.Username, web.Address, web.Port));
        Assert.Equal(["Prod", "Web"], web.GroupPath);
        Assert.Equal(["nginx", "web"], web.Tags);
        Assert.Equal("db, main", parse.Hosts[1].Label);

        var plan = HostImportPlan.Build(parse, HostImportSource.Csv, new HashSet<HostImportKey>());
        var result = plan.Apply(f.Vault);
        Assert.Equal("Imported 2 hosts, 2 groups and 2 identities.", result.Summary);
        var prod = f.Vault.Groups.Single(g => g.Name == "Prod");
        Assert.Equal(prod.Id, f.Vault.Groups.Single(g => g.Name == "Web").ParentId);
        // A second import reuses the groups.
        HostImportPlan.Build(CsvHostImport.Parse("address,group\nnew.lan,prod"), HostImportSource.Csv, new HashSet<HostImportKey>()).Apply(f.Vault);
        Assert.Equal(2, f.Vault.Groups.Count);
    }

    [Fact]
    public void ImportsTelnetAsATelnetHost()
    {
        var plan = HostImportPlan.Build(CsvHostImport.Parse("address,protocol,port\nswitch.lan,telnet,2323"), HostImportSource.Csv, new HashSet<HostImportKey>());
        Assert.Empty(plan.Selected);
        plan.SetAll(true);
        plan.Apply(f.Vault);
        var host = f.Vault.Hosts.Single();
        Assert.Equal(("telnet", (ushort?)2323), (host.Protocol, host.TelnetPort));
    }

    [Fact]
    public void AFileWithNoHostSaysSo()
    {
        var error = Assert.Throws<HostImportException>(() => HostImportSource.Csv.Parse(Encoding.UTF8.GetBytes("label,address\n")));
        Assert.Equal("No hosts found. Check that this is a CSV export.", error.Message);
    }
}
