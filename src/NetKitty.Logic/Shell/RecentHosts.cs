namespace NetKitty.Logic.Shell;

/// Hosts connected to in this run, newest first. Kept in memory only, so the order of
/// someone's connections never reaches the disk unencrypted. The terminal area calls
/// `Record` when a connection opens; the palette and the new-tab launcher read `Ids`.
public sealed class RecentHosts(int limit = 8)
{
    readonly List<string> ids = new();
    public int Limit { get; } = limit;
    public IReadOnlyList<string> Ids => ids;

    public event Action? Changed;

    public void Record(string id)
    {
        ids.Remove(id);
        ids.Insert(0, id);
        if (ids.Count > Limit) ids.RemoveRange(Limit, ids.Count - Limit);
        Changed?.Invoke();
    }

    public void Forget()
    {
        ids.Clear();
        Changed?.Invoke();
    }
}
