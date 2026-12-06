using System.ComponentModel;
using Microsoft.UI.Xaml.Controls;
using NetKitty.Logic.Sftp;

namespace NetKitty.App.Sftp;

/// The SFTP tab. It puts a view in each pane for what the model shows there, and answers
/// the questions connecting asks (a new host's key, a password).
public sealed partial class SftpView : UserControl
{
    public SftpTabModel Model { get; }

    /// One view per pane model, so a pane keeps its scroll and filter while hidden.
    readonly Dictionary<FilePaneModel, FilePaneView> views = new();

    public SftpView(SftpTabModel model)
    {
        Model = model;
        InitializeComponent();
        Transfers.Queue = model.Transfers;
        Loaded += (_, _) =>
        {
            Model.Panes.PropertyChanged += OnPanesChanged;
            Model.Prompts.PropertyChanged += OnPromptChanged;
            Show(PaneSide.Left);
            Show(PaneSide.Right);
            if (Model.Prompts.Current is not null) _ = Answer();
        };
        Unloaded += (_, _) =>
        {
            Model.Panes.PropertyChanged -= OnPanesChanged;
            Model.Prompts.PropertyChanged -= OnPromptChanged;
        };
    }

    void OnPanesChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(SftpPanes.Left)) Show(PaneSide.Left);
        if (e.PropertyName == nameof(SftpPanes.Right)) Show(PaneSide.Right);
    }

    void Show(PaneSide side)
    {
        var host = side == PaneSide.Left ? LeftHost : RightHost;
        if (Model.Panes[side] is { } pane)
        {
            if (!views.TryGetValue(pane, out var view))
            {
                view = new FilePaneView(Model, pane);
                // Only local panes come back; a closed host pane is made anew next time.
                if (pane.IsLocal) views[pane] = view;
            }
            host.Content = view;
        }
        else
        {
            host.Content = new SftpPickerView(Model, side);
        }
        foreach (var stale in views.Keys.Where(key => !key.IsLocal).ToList()) views.Remove(stale);
    }

    void OnPromptChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(SftpPrompts.Current) && Model.Prompts.Current is not null) _ = Answer();
    }

    bool answering;

    async Task Answer()
    {
        if (answering || XamlRoot is not { } root) return;
        answering = true;
        try
        {
            switch (Model.Prompts.Current)
            {
                case HostKeyPrompt key:
                    Model.Prompts.AnswerHostKey(await SftpDialogs.AskHostKey(root, key.Key));
                    break;
                case AuthPrompt auth:
                    Model.Prompts.AnswerAuth(await SftpDialogs.AskAuth(root, auth.Request));
                    break;
            }
        }
        finally
        {
            answering = false;
        }
    }
}
