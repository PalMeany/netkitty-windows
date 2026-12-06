namespace NetKitty.Logic.Terminal;

/// When to open a dropped session again: after 1, 2, 5, 10 and then every 30 seconds, up to
/// a number of tries, as `ReconnectSchedule` on the Mac. Times come in from outside, so that
/// tests need no clock.
public sealed class ReconnectSchedule
{
    public abstract record State
    {
        public sealed record Idle : State;
        /// Counting down to a try. `Attempt` counts from 1.
        public sealed record Waiting(int Attempt, DateTimeOffset Until) : State;
        public sealed record Trying(int Attempt) : State;
        /// Every try failed. The user can still reconnect by hand.
        public sealed record GaveUp(int Attempts) : State;
    }

    /// Seconds before each try. Tries past the end wait as long as the last.
    public static readonly IReadOnlyList<double> Delays = [1, 2, 5, 10, 30];
    public const int DefaultMaxAttempts = 8;
    /// A session that drops again this soon after a try worked counts as the same outage, so
    /// that a server that lets the shell in and drops it at once is not tried forever.
    public static readonly TimeSpan SettleTime = TimeSpan.FromSeconds(15);

    public int MaxAttempts { get; }
    public State Current { get; private set; } = new State.Idle();
    (int Attempt, DateTimeOffset At)? lastSuccess;

    public ReconnectSchedule(int maxAttempts = DefaultMaxAttempts) => MaxAttempts = Math.Max(1, maxAttempts);

    public static TimeSpan Delay(int beforeAttempt) =>
        TimeSpan.FromSeconds(Delays[Math.Min(Math.Max(beforeAttempt, 1), Delays.Count) - 1]);

    public bool IsActive => Current is State.Waiting or State.Trying;

    /// The attempt being counted down to or tried, for the bar under the terminal.
    public int? Attempt => Current switch { State.Waiting w => w.Attempt, State.Trying t => t.Attempt, _ => null };

    /// The connection dropped: start counting down to the first try.
    public void Dropped(DateTimeOffset now)
    {
        if (Current is not State.Idle) return;
        var next = 1;
        if (lastSuccess is { } success && now - success.At < SettleTime) next = success.Attempt + 1;
        lastSuccess = null;
        Schedule(next, now);
    }

    /// Starts the try whose time has come. Returns true when the caller should connect.
    public bool BeginIfDue(DateTimeOffset now)
    {
        if (Current is not State.Waiting waiting || now < waiting.Until) return false;
        Current = new State.Trying(waiting.Attempt);
        return true;
    }

    /// Reconnect Now: skips the rest of the countdown.
    public bool BeginNow()
    {
        if (Current is not State.Waiting waiting) return false;
        Current = new State.Trying(waiting.Attempt);
        return true;
    }

    /// The try failed: wait for the next one, or give up after the last.
    public void AttemptFailed(DateTimeOffset now)
    {
        if (Current is not State.Trying trying) return;
        if (trying.Attempt >= MaxAttempts) Current = new State.GaveUp(trying.Attempt);
        else Schedule(trying.Attempt + 1, now);
    }

    public void Succeeded(DateTimeOffset now)
    {
        if (Current is State.Trying trying) lastSuccess = (trying.Attempt, now);
        Current = new State.Idle();
    }

    /// The user stopped it, disconnected or reconnected by hand.
    public void Cancel()
    {
        Current = new State.Idle();
        lastSuccess = null;
    }

    /// Whole seconds left before the next try, rounded up, while counting down.
    public int? SecondsLeft(DateTimeOffset now) =>
        Current is State.Waiting waiting ? Math.Max(0, (int)Math.Ceiling((waiting.Until - now).TotalSeconds)) : null;

    void Schedule(int attempt, DateTimeOffset now)
    {
        if (attempt > MaxAttempts)
        {
            Current = new State.GaveUp(attempt - 1);
            return;
        }
        Current = new State.Waiting(attempt, now + Delay(attempt));
    }
}
