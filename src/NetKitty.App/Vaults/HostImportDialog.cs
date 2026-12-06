using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using NetKitty.Logic.Import;
using NetKitty.Logic.Vault;

namespace NetKitty.App.Vaults;

/// Import Hosts: pick a client, read the file the user chooses (or PuTTY's sessions on this
/// PC), review, import into the open group.
static class HostImportDialog
{
    public static async void Show(VaultContext c, string? groupId)
    {
        var flow = new HostImportFlow();
        var body = new Border { MinWidth = 520 };
        var dialog = Dialogs.Make(c.Root, "Import Hosts", body, null, "Cancel");

        void Draw()
        {
            switch (flow.Current)
            {
                case HostImportFlow.Step.Source:
                    dialog.PrimaryButtonText = "";
                    dialog.CloseButtonText = "Cancel";
                    body.Child = SourceStep();
                    break;
                case HostImportFlow.Step.Review:
                    dialog.PrimaryButtonText = $"Import {flow.Plan!.Selected.Count}";
                    dialog.IsPrimaryButtonEnabled = flow.Plan.Selected.Count > 0;
                    dialog.SecondaryButtonText = "Back";
                    dialog.CloseButtonText = "Cancel";
                    body.Child = ReviewStep();
                    break;
                case HostImportFlow.Step.Done:
                    dialog.PrimaryButtonText = "";
                    dialog.SecondaryButtonText = "Import More";
                    dialog.CloseButtonText = "Done";
                    body.Child = Nk.Column(Nk.SpaceSm, Nk.Text(flow.Result!.Summary, wrap: true).Id("importResult"),
                        Nk.Column(2, flow.Result.Failures.Select(f => (UIElement)Nk.Caption(f, "NkAccentDangerBrush")).ToArray()));
                    break;
            }
        }

        UIElement SourceStep()
        {
            var picker = new Segmented<HostImportSource>(Enum.GetValues<HostImportSource>().Select(s => (s, s.Title())), flow.Source, "importSource");
            picker.Changed += s => { flow.Source = s; flow.Error = null; Draw(); };
            var actions = Nk.Row(Nk.SpaceSm);
            if (flow.Source == HostImportSource.Putty && OperatingSystem.IsWindows())
                actions.Children.Add(Nk.Primary("Read Sessions on This PC", () =>
                {
                    flow.LoadPuttySessions(new WindowsPuttyRegistry(), HostImportKey.Existing(c.Vault));
                    Draw();
                }, "importPuttyRegistry"));
            actions.Children.Add(Nk.Neutral("Choose File…", async () =>
            {
                if (await FilePicker.ChooseFile(c.Root, flow.Source.FileExtensions()) is not { } path) return;
                await flow.Read(path, HostImportKey.Existing(c.Vault));
                Draw();
            }, "importChooseFile"));
            if (flow.Source == HostImportSource.Csv)
                actions.Children.Add(Nk.Link("Copy a Template", () => Nk.CopyText(CsvHostImport.Template), "importCsvTemplate"));
            var column = Nk.Column(Nk.SpaceMd, picker, Nk.Text(flow.Source.HowTo(), Nk.FontCaption, "NkTextSecondaryBrush", wrap: true, select: true), actions);
            if (flow.Error is { } error) column.Children.Add(Nk.Notice(error, "NkAccentDangerBrush").Id("importError"));
            column.Children.Add(Nk.Caption("Passwords never come across: only addresses, ports, users and folders. Key files are noted, not read.", "NkTextTertiaryBrush"));
            return column;
        }

        UIElement ReviewStep()
        {
            var plan = flow.Plan!;
            var list = Nk.Column(2);
            foreach (var candidate in plan.Candidates)
            {
                var id = candidate.Id;
                var check = Fields.Check("", candidate.IsIncluded && candidate.CanInclude, on =>
                {
                    plan.SetIncluded(id, on);
                    dialog.PrimaryButtonText = $"Import {plan.Selected.Count}";
                    dialog.IsPrimaryButtonEnabled = plan.Selected.Count > 0;
                }, "importRow", candidate.CanInclude);
                var lines = Nk.Column(1, Nk.Text(UntrustedText.SingleLine(candidate.Host.Label, 200)),
                    Nk.Text(string.Join(" · ", new[] { candidate.Host.Target, candidate.GroupText }.Where(s => s.Length > 0)), Nk.FontCaption, "NkTextSecondaryBrush"));
                if (candidate.Note is { } note) lines.Children.Add(Nk.Caption(note, "NkTextTertiaryBrush"));
                list.Children.Add(Nk.Columns("auto,*", check, lines));
            }
            var all = Fields.Check("Choose all", plan.Selected.Count == plan.Candidates.Count(x => x.CanInclude), on => { plan.SetAll(on); Draw(); }, "importAll");
            var where = groupId is null ? "Hosts go to the top of your vault, in groups named after the file’s folders."
                : $"Hosts go into {c.Vault.Group(groupId)?.Name}, in groups named after the file’s folders.";
            return Nk.Column(Nk.SpaceSm,
                Nk.Text($"{flow.FileName}: {plan.Summary}", wrap: true).Id("importSummary"),
                all,
                new ScrollViewer { Content = list, MaxHeight = 360 },
                Nk.Caption(where, "NkTextTertiaryBrush"));
        }

        dialog.PrimaryButtonClick += (_, e) =>
        {
            e.Cancel = true;
            flow.ImportSelected(c.Vault, groupId);
            Draw();
        };
        dialog.SecondaryButtonClick += (_, e) =>
        {
            e.Cancel = true;
            flow.StartOver();
            dialog.SecondaryButtonText = "";
            Draw();
        };
        Draw();
        if (c.Root is not null) await dialog.ShowAsync();
    }
}
