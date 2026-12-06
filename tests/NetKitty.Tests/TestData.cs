using NetKitty.Core.Ffi;

namespace NetKitty.Tests;

static class TestData
{
    public static HostRecord Host(string label, string address, ushort port = 22) => new(
        Id: null, Label: label, Address: address, Port: port, GroupId: null, IdentityId: null,
        Tags: [], Notes: null, KeepaliveSecs: null, JumpHostIds: [], AgentForwarding: false,
        StartupSnippetId: null, ReadOnly: false, ExtraJson: "{}", Env: [], Charset: null,
        Backspace: null, Proxy: null, Protocol: null, TelnetPort: null, MoshServer: null);
}
