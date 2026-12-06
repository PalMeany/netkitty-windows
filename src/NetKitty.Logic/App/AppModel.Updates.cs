using NetKitty.Logic.Updates;

namespace NetKitty.Logic.App;

/// Updates (Settings → About). Owner: platform.
public sealed partial class AppModel
{
    /// The app sets this to `Updaters.ForThisProcess` before it builds the model; tests leave
    /// the default, which never touches the network.
    public static Func<IUpdater> UpdaterFactory { get; set; } = () => new NoUpdater();

    public UpdatesModel Updates => updates ??= new UpdatesModel(UpdaterFactory(), Preferences, Post);
    UpdatesModel? updates;
}
