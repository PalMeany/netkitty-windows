using CommunityToolkit.Mvvm.ComponentModel;

namespace NetKitty.Logic.Vault;

/// What every inspector shares: a draft of one item that saves itself a moment after the last
/// change (there is no Save button), and once more when the inspector closes. A draft that is
/// not valid yet waits; a new item nobody filled in is never written.
public abstract partial class ItemEditor : ObservableObject
{
    protected VaultModel Vault { get; }
    readonly Debouncer debouncer;
    /// Set while the editor fills its own fields, so that doing so saves nothing.
    protected bool Loading { get; set; }

    /// The last save's failure, in words for the inspector.
    [ObservableProperty] private string? error;

    protected ItemEditor(VaultModel vault, TimeSpan? delay)
    {
        Vault = vault;
        debouncer = new Debouncer(delay ?? Debouncer.SaveDelay);
    }

    /// Written by a newer NetKitty, or in a read-only team vault: shown, never saved.
    public abstract bool IsReadOnly { get; }

    /// The saved item's ID, or null for a draft.
    public abstract string? ItemId { get; }

    public bool IsNew => ItemId is null;

    public bool IsSavePending => debouncer.IsPending;

    /// Writes the item now if it is valid and changed.
    public abstract void SaveNow();

    /// A field changed: save once typing pauses.
    protected void Edited()
    {
        if (Loading || IsReadOnly || IsRemoved) return;
        debouncer.Schedule(SaveNow);
    }

    /// Saves what is pending now: on close, on Connect, when another card is picked.
    public void Flush()
    {
        debouncer.Cancel();
        if (IsRemoved) return;
        SaveNow();
    }

    /// The inspector closes or turns to another item: save what is pending. The host editor
    /// also turns typed credentials into an identity then, as the Mac does on leaving a host.
    public virtual void Leave() => Flush();

    /// Drops what is pending without saving it: after Delete.
    public void Discard() => debouncer.Cancel();

    /// Deletes the saved item. False with `Error` set when the vault refused.
    public bool Remove()
    {
        Discard();
        if (ItemId is not { } id) return IsRemoved = true;
        return IsRemoved = Attempt(() => Vault.Delete(id));
    }

    /// Removed: nothing is saved any more. The inspector closes after Remove, and closing
    /// flushes; that wrote the item back, so removing a host from its inspector kept it.
    public bool IsRemoved { get; private set; }

    protected bool Attempt(Action action)
    {
        try
        {
            action();
            Error = null;
            return true;
        }
        catch (Exception e)
        {
            Error = ErrorText.Display(e);
            return false;
        }
    }
}
