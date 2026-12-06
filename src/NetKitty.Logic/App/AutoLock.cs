using CommunityToolkit.Mvvm.ComponentModel;

namespace NetKitty.Logic.App;

/// Locks after idle, on sleep and when the session locks (Win+L). The window feeds this with
/// the events only Windows sees; this decides.
public sealed partial class AutoLock : ObservableObject
{
    public static IReadOnlyList<(int Minutes, string Title)> Choices { get; } =
    [
        (1, "1 minute"), (5, "5 minutes"), (15, "15 minutes"), (30, "30 minutes"), (60, "1 hour"), (0, "Never"),
    ];

    /// How long past the idle limit a credential change on screen can hold off the lock.
    public static readonly TimeSpan MaxHold = TimeSpan.FromMinutes(15);

    readonly IPreferenceStore preferences;
    DateTimeOffset lastActivity = DateTimeOffset.Now;

    [ObservableProperty] private int minutes;
    [ObservableProperty] private bool lockOnSleep;

    public Action? OnLock { get; set; }
    /// True while locking would throw away work the user can't get back. An idle lock waits
    /// for that, but only for `MaxHold`: what is on screen may be a secret.
    public Func<bool>? HoldsIdleLock { get; set; }

    public AutoLock(IPreferenceStore preferences)
    {
        this.preferences = preferences;
        minutes = preferences.GetInt(PreferenceKeys.AutoLockMinutes, 15);
        lockOnSleep = preferences.GetBool(PreferenceKeys.LockOnSleep, true);
    }

    partial void OnMinutesChanged(int value) => preferences.Set(PreferenceKeys.AutoLockMinutes, value);
    partial void OnLockOnSleepChanged(bool value) => preferences.Set(PreferenceKeys.LockOnSleep, value);

    public void MarkActive(DateTimeOffset? now = null) => lastActivity = now ?? DateTimeOffset.Now;

    /// True once `Minutes` have passed since the last activity at `now`.
    public bool IsIdle(DateTimeOffset now) => Minutes > 0 && now - lastActivity >= TimeSpan.FromMinutes(Minutes);

    /// The idle timer's tick.
    public void Tick(DateTimeOffset? at = null)
    {
        var now = at ?? DateTimeOffset.Now;
        if (!IsIdle(now)) return;
        var held = now - lastActivity - TimeSpan.FromMinutes(Minutes);
        if (held < MaxHold && HoldsIdleLock?.Invoke() == true) return;
        OnLock?.Invoke();
    }

    /// The PC went to sleep, or its session locked.
    public void MachineWentAway()
    {
        if (LockOnSleep) OnLock?.Invoke();
    }
}
