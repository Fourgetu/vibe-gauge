using VibeGauge.Core;
using VibeGauge.Windows.Services;
using Xunit;

namespace VibeGauge.Windows.Tests;

public class OfficialPollingTests
{
    [Fact]
    public void OnlyCpaPollsAtSixtySeconds()
    {
        var cpa = new OfficialSources.PollGroup(OfficialSources.CpaInterval);
        var other = new OfficialSources.PollGroup(OfficialSources.OtherInterval);
        int bills = 0, sites = 0;
        var start = DateTimeOffset.UnixEpoch;
        void Tick(int seconds)
        {
            cpa.Scan(start.AddSeconds(seconds), () => { bills++; return Task.FromResult<IReadOnlyList<PlatformStatus>>([]); });
            other.Scan(start.AddSeconds(seconds), () => { sites++; return Task.FromResult<IReadOnlyList<PlatformStatus>>([]); });
        }
        Tick(0); Tick(59); Assert.Equal((1, 1), (bills, sites));
        Tick(60); Tick(120); Tick(179); Assert.Equal((3, 1), (bills, sites));
        Tick(180); Assert.Equal((4, 2), (bills, sites));
    }

    [Fact]
    public void InvalidationDiscardsOldResponseWithoutOverlappingRequests()
    {
        var group = new OfficialSources.PollGroup(OfficialSources.CpaInterval);
        var start = DateTimeOffset.UnixEpoch;
        var slow = new TaskCompletionSource<IReadOnlyList<PlatformStatus>>();
        var count = 0;
        Task<IReadOnlyList<PlatformStatus>> Fetch() { count++; return slow.Task; }
        group.Scan(start, Fetch);
        group.Invalidate();
        group.Scan(start.AddMinutes(2), Fetch);
        Assert.Equal(1, count);
        slow.SetResult([CpaBilling.Failure("old", "old")]);
        Assert.Empty(group.Scan(start.AddMinutes(2), Fetch));
        Assert.Equal(2, count);
    }
}
