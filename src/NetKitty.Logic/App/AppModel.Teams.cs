namespace NetKitty.Logic.App;

/// Teams hooks the app's lifecycle calls. Filled in with the Teams model.
public sealed partial class AppModel
{
    Task TeamsDidUnlock() => Task.CompletedTask;
    Task TeamsSync() => Task.CompletedTask;
    void TeamsReset(string reason) { }
}
