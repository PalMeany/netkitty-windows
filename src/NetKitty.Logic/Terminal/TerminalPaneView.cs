namespace NetKitty.Logic.Terminal;

/// What the app asks of the view showing a pane: TerminalView in the app. The pane holds it
/// while the view is attached (`TerminalSessionModel.View`).
public interface ITerminalPaneView
{
    void FocusTerminal();
    /// Finds the next (or previous) match. Results come back through `SearchResults`.
    void Search(string query, bool caseSensitive, bool regex, bool backwards, bool incremental);
    void ClearSearch();
    void CopySelection();
    void Paste();
    void SelectAll();
    void ClearScreen();
    void ScrollToTop();
    void ScrollToBottom();
    void ScrollPages(int pages);
    /// The current match (from 0, or -1) and how many there are.
    event Action<int, int>? SearchResults;
}
