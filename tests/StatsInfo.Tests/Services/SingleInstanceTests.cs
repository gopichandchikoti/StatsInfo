using StatsInfo.Helpers;
using Xunit;

namespace StatsInfo.Tests.Services;

public class SingleInstanceTests
{
    [Fact]
    public async Task ASecondLaunch_ShowsTheRunningCopy_AndALaterLaunchCanStartAgain()
    {
        string profile = $@"C:\{Guid.NewGuid():N}\settings.json";
        var shown = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using (var first = new SingleInstance(profile))
        {
            Assert.True(first.IsFirst);
            first.OnAnotherLaunch(() => shown.TrySetResult());
            using var second = new SingleInstance(profile.ToUpperInvariant());
            Assert.False(second.IsFirst);
            await shown.Task.WaitAsync(TimeSpan.FromSeconds(5));
            using var otherProfile = new SingleInstance(profile + ".other");
            Assert.True(otherProfile.IsFirst); // An isolated profile may still run beside it.
        }
        using var restarted = new SingleInstance(profile);
        Assert.True(restarted.IsFirst);
    }

    [Fact]
    public void ClosingAndReopeningAtOnce_NeverMistakesTheClosedCopyForARunningOne()
    {
        string profile = $@"C:\{Guid.NewGuid():N}\settings.json";
        for (int i = 0; i < 500; i++)
        {
            using var copy = new SingleInstance(profile);
            Assert.True(copy.IsFirst, $"Launch {i + 1} thought another copy was running.");
            copy.OnAnotherLaunch(() => { });
        }
    }
}
