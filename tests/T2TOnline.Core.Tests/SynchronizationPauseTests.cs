using T2TOnline.Core.Timing;

namespace T2TOnline.Core.Tests;

public sealed class SynchronizationPauseTests
{
    [Fact]
    public void RejoinDuringPauseThenResumeCannotRestoreZero()
    {
        var hold = new SynchronizationPause();
        Assert.Equal(0, hold.Hold(0, menuPaused: true));
        Assert.Equal(0, hold.Hold(1, menuPaused: false));
        Assert.Equal(1, hold.Release(0, menuPaused: false));
    }

    [Fact]
    public void SyncCompletionCannotUnpauseAnOpenMenu()
    {
        var hold = new SynchronizationPause();
        Assert.Equal(0, hold.Hold(1, menuPaused: false));
        Assert.Equal(0, hold.Release(0, menuPaused: true));
        Assert.Equal(1, hold.Release(1, menuPaused: false));
    }

    [Fact]
    public void NativePauseNeverBecomesOwnedBySynchronization()
    {
        var hold = new SynchronizationPause();
        Assert.Equal(0, hold.Hold(0, menuPaused: false));
        Assert.Equal(1, hold.Release(1, menuPaused: false));
    }

    [Fact]
    public void SlowMotionIsRestoredAndExternalResumeIsPreserved()
    {
        var hold = new SynchronizationPause();
        Assert.Equal(0, hold.Hold(0.5f, menuPaused: false));
        Assert.Equal(0.5f, hold.Release(0, menuPaused: false));
        Assert.Equal(0, hold.Hold(1, menuPaused: false));
        Assert.Equal(0.75f, hold.Release(0.75f, menuPaused: false));
    }
}
