using NetKitty.Core.Ffi;
using NetKitty.Logic.Vault;

namespace NetKitty.Tests.Vault;

/// A real core on a local vault in a temporary folder, and the vault model over it. The core is
/// disposed before the folder goes, since Windows keeps open files locked.
public sealed class VaultFixture : IDisposable
{
    public string Dir { get; } = Directory.CreateTempSubdirectory("nk-vault-").FullName;
    public NetKittyCore Core { get; }
    public VaultModel Vault { get; } = new();

    public VaultFixture()
    {
        Core = new NetKittyCore(Path.Combine(Dir, "vault.db"), "test", ClientPlatform.Windows, new MemorySecretStore(), null, false);
        Core.CreateLocalVault().GetAwaiter().GetResult();
        Vault.Core = Core;
        Vault.Reload();
    }

    public HostRecord Host(string label, string address = "192.0.2.1", string? groupId = null, string? identityId = null, params string[] tags) =>
        Vault.Host(Vault.Save(Drafts.Host(groupId) with { Label = label, Address = address, IdentityId = identityId, Tags = tags }))!;

    public GroupRecord Group(string name, string? parentId = null, string? identityId = null) =>
        Vault.Group(Vault.Save(Drafts.Group(parentId) with { Name = name, DefaultIdentityId = identityId }))!;

    public IdentityRecord Identity(string username, string? label = null, string? password = null) =>
        Vault.Identity(Vault.Save(Drafts.Identity() with { Label = label ?? username, Username = username, Password = password }))!;

    public void Dispose()
    {
        Vault.Core = null;
        Core.Dispose();
        try { Directory.Delete(Dir, true); } catch (IOException) { }
    }
}
