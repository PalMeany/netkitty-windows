using System.Text;
using NetKitty.Core.Ffi;
using NetKitty.Logic.Terminal;

namespace NetKitty.Tests.Terminal;

sealed class FakeMultiplayerSession : IMultiplayerSession, IDisposable
{
    public string ShareLink = "https://sync.example/terminal-share#s.j.k";
    public readonly List<bool> Allowed = [];
    public readonly List<string> Sizes = [];
    public readonly List<byte[]> Output = [];
    public readonly List<byte[]> Input = [];
    public readonly Dictionary<string, bool> CanType = [];
    public readonly List<string> Kicked = [];
    public bool Stopped;
    public bool Disposed;

    public void AllowInput(bool allow) => Allowed.Add(allow);
    public bool IsOwner() => true;
    public void Kick(string participantId) => Kicked.Add(participantId);
    public string? Link() => ShareLink;
    public void Resize(ushort cols, ushort rows) => Sizes.Add($"{cols}x{rows}");
    public void SendInput(byte[] bytes) => Input.Add(bytes);
    public void SendOutput(byte[] bytes) => Output.Add(bytes);
    public void SetCanType(string participantId, bool canType) => CanType[participantId] = canType;
    public string ShareId() => "share-1";
    public void Stop() => Stopped = true;
    public void Dispose() => Disposed = true;
}

sealed class FakeMultiplayerBackend : IMultiplayerBackend
{
    public FakeMultiplayerSession Session = new();
    public MultiplayerDelegate? Delegate;
    public TerminalShareOptions? LastOptions;
    public Exception? Error;
    /// Holds the next start or join until set, when not null.
    public TaskCompletionSource? Gate;
    public readonly List<string> Calls = [];
    public OfferedTerminalShare[] Offered = [];
    public TeamRecord[] Teams = [];
    public readonly Dictionary<string, TeamMemberRecord[]> Members = [];

    async Task<IMultiplayerSession> Session_(string call, MultiplayerDelegate @delegate)
    {
        Calls.Add(call);
        if (Error is { } error) throw error;
        Delegate = @delegate;
        if (Gate is { } gate) await gate.Task;
        return Session;
    }

    public Task<IMultiplayerSession> StartShare(TerminalShareOptions options, MultiplayerDelegate @delegate)
    {
        LastOptions = options;
        return Session_("startShare", @delegate);
    }

    public Task<IMultiplayerSession> JoinLink(string link, MultiplayerDelegate @delegate) => Session_("joinShare link", @delegate);
    public Task<IMultiplayerSession> JoinOffered(string shareId, MultiplayerDelegate @delegate) => Session_($"joinShare {shareId}", @delegate);
    public Task<OfferedTerminalShare[]> ListTerminalShares() => Error is { } e ? Task.FromException<OfferedTerminalShare[]>(e) : Task.FromResult(Offered);
    public Task<TeamRecord[]> ListTeams() => Task.FromResult(Teams);
    public Task<TeamMemberRecord[]> ListTeamMembers(string teamId) =>
        Members.TryGetValue(teamId, out var members) ? Task.FromResult(members) : Task.FromException<TeamMemberRecord[]>(new CoreException.NotFound());
}

sealed class RecordingScreen : IMultiplayerScreen
{
    public readonly List<byte> Bytes = [];
    public (int Cols, int Rows)? Size;
    public string? EndedMessage;
    public string Text => Encoding.UTF8.GetString(Bytes.ToArray());
    public void Show(byte[] bytes) => Bytes.AddRange(bytes);
    public void Resize(int cols, int rows) => Size = (cols, rows);
    public void Ended(string message) => EndedMessage = message;
}

static class Multiplayer
{
    /// Runs posted work at once, so tests are synchronous.
    public static readonly Action<Action> Inline = action => action();

    public static ParticipantRecord Participant(string id, bool owner = false, bool canType = false, string? email = null) =>
        new(id, owner, $"acct-{id}", email ?? $"{id}@example.com", canType);

    public static TeamMemberRecord Member(string accountId, string email, bool pending = false) =>
        new(accountId, email, TeamRoleKind.Member, pending, "pk", true);
}
