using NetKitty.Logic.App;
using Xunit;

namespace NetKitty.Tests.App;

public class AutoLockTests
{
    [Fact]
    public void NeverMeansNever()
    {
        var locks = 0;
        var autoLock = new AutoLock(new MemoryPreferences()) { OnLock = () => locks++ };
        autoLock.Minutes = 0;
        autoLock.MarkActive(DateTimeOffset.Now.AddDays(-2));
        autoLock.Tick();
        Assert.Equal(0, locks);
    }

    [Fact]
    public void WorkOnScreenHoldsTheIdleLockForAWhileOnly()
    {
        var locks = 0;
        var autoLock = new AutoLock(new MemoryPreferences()) { OnLock = () => locks++, HoldsIdleLock = () => true };
        autoLock.Minutes = 1;
        var start = DateTimeOffset.Now;
        autoLock.MarkActive(start);
        autoLock.Tick(start.AddMinutes(10));
        Assert.Equal(0, locks);
        autoLock.Tick(start.AddMinutes(17));
        Assert.Equal(1, locks);
    }

    [Fact]
    public void SleepLocksOnlyWhenAsked()
    {
        var locks = 0;
        var autoLock = new AutoLock(new MemoryPreferences()) { OnLock = () => locks++ };
        autoLock.MachineWentAway();
        autoLock.LockOnSleep = false;
        autoLock.MachineWentAway();
        Assert.Equal(1, locks);
    }
}
