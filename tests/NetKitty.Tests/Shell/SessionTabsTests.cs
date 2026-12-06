using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using NetKitty.Logic.Shell;
using Xunit;

namespace NetKitty.Tests.Shell;

public partial class SessionTabsTests
{
    sealed partial class FakeSession : ObservableObject, ITabContent
    {
        [ObservableProperty] private string title = "host";
        [ObservableProperty] private TabStatus tabStatus = TabStatus.Connecting;
        public int LiveCount { get; set; }
        public bool Closed { get; private set; }
        public void Close() => Closed = true;
    }

    static TabItem Session(string title = "host", int live = 0) =>
        new() { Kind = TabKind.Terminal, Content = new FakeSession { Title = title, LiveCount = live } };

    [Fact]
    public void StartsWithPinnedVaultsAndSftp()
    {
        var tabs = new SessionTabs();
        Assert.Equal([TabKind.Vaults, TabKind.Sftp], tabs.Items.Select(t => t.Kind));
        Assert.Same(tabs.VaultsTab, tabs.Selected);
        Assert.True(tabs.VaultsTab.IsSelected);
    }

    [Fact]
    public void AddsAfterTheSelectedSessionAndShowsIt()
    {
        var tabs = new SessionTabs();
        var a = tabs.Add(Session("a"));
        var b = tabs.Add(Session("b"));
        tabs.Select(a);
        var c = tabs.Add(Session("c"));
        Assert.Equal(["a", "c", "b"], tabs.Sessions.Select(t => t.Title));
        Assert.Same(c, tabs.Selected);
        Assert.False(a.IsSelected);
        Assert.True(c.IsSelected);
        _ = b;
    }

    [Fact]
    public void MirrorsTheContentsTitleAndStatus()
    {
        var content = new FakeSession { Title = "web" };
        var tab = new TabItem { Kind = TabKind.Terminal, Content = content };
        Assert.Equal("web", tab.Title);
        content.Title = "web-2";
        content.TabStatus = TabStatus.Failed;
        Assert.Equal("web-2", tab.DisplayTitle);
        Assert.Equal(TabStatus.Failed, tab.Status);
    }

    sealed partial class PlainModel : ObservableObject
    {
        [ObservableProperty] private string title = "plain";
    }

    [Fact]
    public void MirrorsATitlePropertyWithoutTheInterface()
    {
        var model = new PlainModel();
        var tab = new TabItem { Kind = TabKind.Terminal, Content = model };
        model.Title = "renamed";
        Assert.Equal("renamed", tab.Title);
    }

    [Fact]
    public async Task ClosingShowsTheTabLastShownBefore()
    {
        var tabs = new SessionTabs();
        var a = tabs.Add(Session("a"));
        var b = tabs.Add(Session("b"));
        var c = tabs.Add(Session("c"));
        tabs.Select(a);
        tabs.Select(c);
        Assert.True(await tabs.Close(c));
        Assert.Same(a, tabs.Selected);
        Assert.True(((FakeSession)c.Content!).Closed);
        Assert.True(await tabs.Close(a));
        Assert.Same(b, tabs.Selected);
        Assert.True(await tabs.Close(b));
        Assert.Same(tabs.VaultsTab, tabs.Selected);
    }

    [Fact]
    public async Task PinnedTabsNeverClose()
    {
        var tabs = new SessionTabs();
        Assert.False(await tabs.Close(tabs.VaultsTab));
        Assert.False(await tabs.CloseActive());
        Assert.Equal(2, tabs.Items.Count);
    }

    [Fact]
    public async Task AsksBeforeClosingLiveSessions()
    {
        var tabs = new SessionTabs();
        var asked = new List<int>();
        var answer = false;
        tabs.ConfirmClose = n => { asked.Add(n); return Task.FromResult(answer); };
        var live = tabs.Add(Session("live", live: 2));
        Assert.False(await tabs.Close(live));
        Assert.Contains(live, tabs.Items);
        answer = true;
        Assert.True(await tabs.Close(live));
        Assert.Equal([2, 2], asked);
        var idle = tabs.Add(Session("idle"));
        Assert.True(await tabs.Close(idle));
        Assert.Equal(2, asked.Count);
    }

    [Fact]
    public async Task ClosesOthersAndRaisesClosed()
    {
        var tabs = new SessionTabs();
        var closed = new List<string>();
        tabs.TabClosed += t => closed.Add(t.Title);
        tabs.Add(Session("a"));
        var keep = tabs.Add(Session("b"));
        tabs.Add(Session("c"));
        Assert.True(await tabs.CloseOthers(keep));
        Assert.Equal(["b"], tabs.Sessions.Select(t => t.Title));
        Assert.Same(keep, tabs.Selected);
        Assert.Equal(["a", "c"], closed.Order());
    }

    [Fact]
    public void SelectsByNumberWithNineAsTheLast()
    {
        var tabs = new SessionTabs();
        var a = tabs.Add(Session("a"));
        var b = tabs.Add(Session("b"));
        tabs.SelectNumber(1);
        Assert.Same(tabs.VaultsTab, tabs.Selected);
        tabs.SelectNumber(2);
        Assert.Same(tabs.SftpTab, tabs.Selected);
        tabs.SelectNumber(3);
        Assert.Same(a, tabs.Selected);
        tabs.SelectNumber(9);
        Assert.Same(b, tabs.Selected);
        tabs.SelectNumber(8);
        Assert.Same(b, tabs.Selected);
    }

    [Fact]
    public void NextAndPreviousWrap()
    {
        var tabs = new SessionTabs();
        var a = tabs.Add(Session("a"));
        tabs.SelectNext();
        Assert.Same(tabs.VaultsTab, tabs.Selected);
        tabs.SelectPrevious();
        Assert.Same(a, tabs.Selected);
        tabs.SelectPrevious();
        Assert.Same(tabs.SftpTab, tabs.Selected);
    }

    [Fact]
    public void MovesTheSelectedTabWithoutPassingThePinnedOnes()
    {
        var tabs = new SessionTabs();
        tabs.Add(Session("a"));
        var b = tabs.Add(Session("b"));
        tabs.MoveSelected(-1);
        Assert.Equal(["b", "a"], tabs.Sessions.Select(t => t.Title));
        tabs.MoveSelected(-1);
        Assert.Equal(["b", "a"], tabs.Sessions.Select(t => t.Title));
        Assert.Equal(TabKind.Sftp, tabs.Items[1].Kind);
        tabs.Move(b, 5);
        Assert.Equal(["a", "b"], tabs.Sessions.Select(t => t.Title));
    }

    [Fact]
    public void RenamesAndGivesTheTitleBack()
    {
        var tabs = new SessionTabs();
        var a = tabs.Add(Session("a"));
        tabs.Rename(a, "  prod  ");
        Assert.Equal("prod", a.DisplayTitle);
        tabs.Rename(a, " ");
        Assert.Equal("a", a.DisplayTitle);
    }

    [Fact]
    public void CloseAllEndsEverySession()
    {
        var tabs = new SessionTabs();
        var a = tabs.Add(Session("a", live: 1));
        tabs.ConfirmClose = _ => throw new InvalidOperationException("must not ask");
        tabs.CloseAll();
        Assert.Empty(tabs.Sessions);
        Assert.True(((FakeSession)a.Content!).Closed);
        Assert.Same(tabs.VaultsTab, tabs.Selected);
    }
}
