using CanliSkor.Infrastructure.ApiFootball;
using Microsoft.Extensions.Time.Testing;

namespace CanliSkor.Infrastructure.Tests.ApiFootball;

public class ApiFootballQuotaTests
{
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 12, 27, 14, 0, 0, TimeSpan.Zero));
    private readonly ApiFootballQuota _quota;

    public ApiFootballQuotaTests() => _quota = new ApiFootballQuota(_time, keepUnused: 20);

    [Fact]
    public void After_a_start_nothing_is_sent_before_the_site_told_its_count()
    {
        Assert.False(_quota.IsKnown);
        Assert.False(_quota.TryTake(keep: 0));
        Assert.Equal(0, _quota.Spendable(keep: 0));
        Assert.True(_quota.TryTakeForCount());

        _quota.Learn(used: 78, limit: 100);

        // 22 left, 20 of them never used.
        Assert.Equal([true, true, false], new[] { _quota.TryTake(0), _quota.TryTake(0), _quota.TryTake(0) });
    }

    [Fact]
    public void What_is_kept_aside_is_there_for_what_matters_more()
    {
        _quota.Learn(used: 75, limit: 100);

        Assert.Equal(3, _quota.Spendable(keep: 2));
        Assert.Equal(3, TakeAll(keep: 2));
        Assert.Equal(2, TakeAll(keep: 0));
    }

    [Fact]
    public void The_lower_count_is_believed()
    {
        _quota.Learn(used: 50, limit: 100);

        // The site's own has been seen to jump back up.
        _quota.Learn(today: 99, thisMinute: 9);
        Assert.Equal(30, _quota.Spendable(0));
        _quota.Learn(today: 41, thisMinute: null);
        Assert.Equal(21, _quota.Spendable(0));
        _quota.Learn(today: null, thisMinute: null);
        _quota.Learn(today: -1, thisMinute: null);
        Assert.Equal(21, _quota.Spendable(0));
        _quota.Learn(used: 10, limit: 100);
        Assert.Equal(21, _quota.Spendable(0));
    }

    [Fact]
    public void No_more_than_the_plan_allows_in_a_minute()
    {
        _quota.Learn(used: 0, limit: 100);

        Assert.Equal(ApiFootballQuota.PerMinute, Enumerable.Range(0, 20).Count(_ => _quota.TryTake(0)));
        _time.Advance(TimeSpan.FromMinutes(1));
        Assert.True(_quota.TryTake(0));

        // Somebody else with the same key was faster.
        _quota.Learn(today: 80, thisMinute: 0);
        Assert.False(_quota.TryTake(0));
        _time.Advance(TimeSpan.FromMinutes(1));
        Assert.True(_quota.TryTake(0));
    }

    [Fact]
    public void A_new_day_begins_at_midnight_utc_and_its_count_is_asked_for_too()
    {
        _quota.Learn(used: 100, limit: 100);

        // Midnight in Istanbul is three hours early.
        _time.SetUtcNow(new DateTimeOffset(2026, 12, 27, 21, 30, 0, TimeSpan.Zero));
        Assert.True(_quota.IsKnown);
        Assert.False(_quota.TryTake(0));

        _time.SetUtcNow(new DateTimeOffset(2026, 12, 28, 0, 0, 1, TimeSpan.Zero));
        Assert.False(_quota.IsKnown);
        Assert.False(_quota.TryTake(0));
        Assert.False(_quota.TryTakeForCount());

        _time.Advance(ApiFootballQuota.SettleAfterMidnight);
        Assert.True(_quota.TryTakeForCount());
        _quota.Learn(used: 0, limit: 100);
        Assert.True(_quota.TryTake(0));
    }

    [Fact]
    public void A_pause_is_never_cut_short_and_never_longer_than_a_day()
    {
        _quota.Learn(used: 0, limit: 100);
        _quota.PauseFor(TimeSpan.FromMinutes(10));
        _quota.PauseFor(TimeSpan.FromMinutes(1));

        _time.Advance(TimeSpan.FromMinutes(9));
        Assert.False(_quota.TryTake(0));
        Assert.False(_quota.TryTakeForCount());
        _time.Advance(TimeSpan.FromMinutes(1));
        Assert.True(_quota.TryTake(0));

        _quota.PauseFor(TimeSpan.FromDays(3650));
        _time.Advance(TimeSpan.FromDays(1));
        Assert.True(_quota.TryTakeForCount());
    }

    private int TakeAll(int keep) => Enumerable.Range(0, 30).Count(_ =>
    {
        _time.Advance(TimeSpan.FromMinutes(1));
        return _quota.TryTake(keep);
    });
}
