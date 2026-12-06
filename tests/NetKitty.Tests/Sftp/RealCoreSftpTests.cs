using System.Diagnostics;
using System.Net.Sockets;
using NetKitty.Core.Ffi;
using NetKitty.Logic.Sftp;
using Xunit;

namespace NetKitty.Tests.Sftp;

/// The SFTP tab against the real core and a real SSH server: an `sshd` of this user's own,
/// on loopback and a random high port, with a host key, an authorized key and a folder made
/// for the test. Runs where `/usr/sbin/sshd` can (the Mac); elsewhere it passes untested.
public class RealCoreSftpTests : IDisposable
{
    readonly TempFolder root = new();
    Process? sshd;
    NetKittyCore? core;

    public void Dispose()
    {
        try { sshd?.Kill(); sshd?.WaitForExit(2000); } catch (Exception) { }
        sshd?.Dispose();
        core?.Dispose();
        root.Dispose();
    }

    static bool CanRun => OperatingSystem.IsMacOS() && File.Exists("/usr/sbin/sshd") && File.Exists("/usr/bin/ssh-keygen");

    /// Trusts the test server's key and answers no questions: the key signs in.
    sealed class TestPrompts : HostKeyVerifier, AuthPrompter
    {
        public int KeysShown;
        public Task<bool> ConfirmNewHost(PresentedHostKey key)
        {
            KeysShown++;
            return Task.FromResult(true);
        }
        public Task<AuthPromptResponse> Prompt(AuthPromptRequest request) =>
            Task.FromResult<AuthPromptResponse>(new AuthPromptResponse.Cancelled());
    }

    async Task<(string HostId, string Files)> StartServer()
    {
        var files = root.Folder("server-files");
        File.WriteAllText(Path.Combine(files, "hello.txt"), "hello from the host");
        Directory.CreateDirectory(Path.Combine(files, "logs"));

        core = new NetKittyCore(root.Combine("vault.db"), "test", ClientPlatform.Windows, new MemorySecretStore(), null, false);
        await core.CreateLocalVault();
        var keyId = core.GenerateSshKey("sftp test");
        var publicKey = core.ListSshKeys().Single(key => key.Id == keyId).PublicOpenssh;
        File.WriteAllText(root.Combine("authorized_keys"), publicKey + "\n");

        var keygen = Process.Start(new ProcessStartInfo("/usr/bin/ssh-keygen", ["-q", "-t", "ed25519", "-N", "", "-f", root.Combine("hostkey")])
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        })!;
        await keygen.WaitForExitAsync();

        var port = 20000 + Random.Shared.Next(40000);
        File.WriteAllText(root.Combine("sshd_config"), string.Join("\n",
            $"Port {port}",
            "ListenAddress 127.0.0.1",
            $"HostKey {root.Combine("hostkey")}",
            $"AuthorizedKeysFile {root.Combine("authorized_keys")}",
            "PasswordAuthentication no",
            "KbdInteractiveAuthentication no",
            "UsePAM no",
            "StrictModes no",
            "PidFile none",
            $"Subsystem sftp internal-sftp -d {files}",
            ""));
        sshd = Process.Start(new ProcessStartInfo("/usr/sbin/sshd", ["-D", "-e", "-f", root.Combine("sshd_config")])
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        })!;
        for (var i = 0; i < 100; i++)
        {
            try
            {
                using var probe = new TcpClient();
                await probe.ConnectAsync("127.0.0.1", port);
                break;
            }
            catch (SocketException) { await Task.Delay(50); }
        }

        var identityId = core.SaveIdentity(new IdentityRecord(null, "me", Environment.UserName, null, keyId, false, "{}"));
        var hostId = core.SaveHost(TestData.Host("loopback", "127.0.0.1", (ushort)port) with { IdentityId = identityId });
        return (hostId, files);
    }

    [Fact]
    public async Task BrowsesUploadsDownloadsAndChangesFilesOnARealHost()
    {
        if (!CanRun) return;
        var (hostId, files) = await StartServer();
        var prompts = new TestPrompts();
        var local = root.Folder("local");
        File.WriteAllText(Path.Combine(local, "up.txt"), new string('u', 300_000));
        var tab = new SftpTabModel([.. core!.ListHosts()], _ => new CoreSftpConnector(core, prompts, prompts),
            () => new LocalFileSource(local), UiDispatcher.Inline);
        tab.Copier.StagingRoot = root.Folder("staging");

        await tab.StartAsync();
        await tab.ShowAsync(PaneSource.Host(hostId), PaneSide.Right);
        var remote = tab.Panes.Right!;
        Assert.True(remote.IsReady, remote.Failure);
        Assert.Equal(1, prompts.KeysShown);
        Assert.Equal("loopback", remote.Title);
        Assert.Equal(files, remote.Path.Replace("/private/var/", "/var/"));
        Assert.Equal(["logs", "hello.txt"], remote.Rows.Where(row => !row.IsParent).Select(row => row.Name));
        Assert.NotNull(remote.Entries.Single(entry => entry.Name == "hello.txt").ModeText);

        // Upload, with progress through the core's delegate.
        var left = tab.Panes.Left!;
        var upload = await tab.SendAsync(left, left.Entries.Where(entry => entry.Name == "up.txt").ToList(), remote);
        Assert.True(upload.IsClean, upload.Message);
        Assert.Equal(300_000, new FileInfo(Path.Combine(files, "up.txt")).Length);
        Assert.Equal(TransferState.Finished, tab.Transfers.Items[0].State);
        Assert.Contains(remote.Entries, entry => entry.Name == "up.txt" && entry.Size == 300_000);

        // Download a folder and a file into the local pane.
        File.WriteAllText(Path.Combine(files, "logs", "today.log"), "log line");
        await remote.RefreshAsync();
        var download = await tab.SendAsync(remote, remote.Entries.Where(entry => entry.Name is "hello.txt" or "logs").ToList(), left);
        Assert.True(download.IsClean, download.Message);
        Assert.Equal("hello from the host", File.ReadAllText(Path.Combine(local, "hello.txt")));
        Assert.Equal("log line", File.ReadAllText(Path.Combine(local, "logs", "today.log")));

        // Copy within the host, keeping both.
        var copy = await tab.SendAsync(remote, remote.Entries.Where(entry => entry.Name == "hello.txt").ToList(), remote, ConflictChoice.KeepBoth);
        Assert.True(copy.IsClean, copy.Message);
        Assert.Equal("hello from the host", File.ReadAllText(Path.Combine(files, "hello 2.txt")));
        Assert.Empty(Directory.EnumerateFileSystemEntries(tab.Copier.StagingRoot));

        // New folder, rename, permissions, delete.
        await remote.CreateFolderAsync("made");
        Assert.True(Directory.Exists(Path.Combine(files, "made")));
        await remote.RenameAsync(remote.Entries.Single(entry => entry.Name == "hello 2.txt"), "renamed.txt");
        Assert.True(File.Exists(Path.Combine(files, "renamed.txt")));
        await remote.SetPermissionsAsync(remote.Entries.Single(entry => entry.Name == "renamed.txt"), Convert.ToUInt32("600", 8));
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(Path.Combine(files, "renamed.txt")));
        Assert.Equal("-rw-------", remote.Entries.Single(entry => entry.Name == "renamed.txt").ModeText);
        await remote.DeleteAsync(remote.Entries.Where(entry => entry.Name is "renamed.txt" or "made").ToList());
        Assert.Null(remote.ErrorMessage);
        Assert.False(File.Exists(Path.Combine(files, "renamed.txt")));
        Assert.False(Directory.Exists(Path.Combine(files, "made")));

        // A folder that isn't empty stays, and says why.
        await remote.DeleteAsync(remote.Entries.Where(entry => entry.Name == "logs").ToList());
        Assert.NotNull(remote.ErrorMessage);
        Assert.True(Directory.Exists(Path.Combine(files, "logs")));

        // Navigation over the wire.
        await remote.OpenAsync(remote.Entries.Single(entry => entry.Name == "logs"));
        Assert.EndsWith("/logs", remote.Path);
        Assert.Equal(["today.log"], remote.Entries.Select(entry => entry.Name));
        await remote.GoBackAsync();
        Assert.Contains(remote.Entries, entry => entry.Name == "logs");

        // Closing the pane closes the connection.
        await tab.ShowAsync(null, PaneSide.Right);
        Assert.Equal(PanePhase.Closed, remote.Phase);
    }

    [Fact]
    public async Task AHostThatRefusesTheKeySaysWhy()
    {
        if (!CanRun) return;
        var (hostId, _) = await StartServer();
        File.WriteAllText(root.Combine("authorized_keys"), "");
        var prompts = new TestPrompts();
        var pane = new FilePaneModel(hostId, "loopback",
            cancel => new CoreSftpConnector(core!, prompts, prompts).OpenAsync(hostId, cancel));
        await pane.StartAsync();
        Assert.Equal(PanePhase.Failed, pane.Phase);
        Assert.StartsWith("The server rejected the SSH key", pane.Failure);
    }
}
