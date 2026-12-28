using CanliSkor.Infrastructure.Http;

namespace CanliSkor.Infrastructure.ApiFootball;

/// <summary>
/// The one place that knows how many requests are left today and whether the site wants to be left alone. Every request
/// asks here first. The count comes from the site after each start and each midnight (UTC, when it starts anew), so a
/// restart never makes a used-up day look like a new one. From then on it is our own count or the site's, whichever
/// is lower: the site's has been seen to lag behind.
/// </summary>
internal sealed class ApiFootballQuota(TimeProvider timeProvider, int keepUnused)
{
    /// <summary>The free plan allows 10.</summary>
    public const int PerMinute = 8;

    /// <summary>So that a clock a little ahead doesn't take yesterday's count for today's.</summary>
    public static readonly TimeSpan SettleAfterMidnight = TimeSpan.FromMinutes(5);

    /// <summary>After "you may not": long enough not to insist, short enough to notice that it was a mistake of theirs.</summary>
    public static readonly TimeSpan PauseWhenRefused = TimeSpan.FromHours(1);

    private static readonly TimeSpan LongestPause = TimeSpan.FromDays(1);

    private readonly Lock _lock = new();
    private readonly RequestBudget _minute = new(timeProvider, PerMinute);
    private DateOnly _day;
    private int? _remaining;
    private bool _isKnown;
    private DateTimeOffset _pausedUntil = DateTimeOffset.MinValue;

    /// <summary>False after a start, at midnight and after a refusal, until the site has told the count.</summary>
    public bool IsKnown
    {
        get
        {
            lock (_lock)
            {
                StartDay();
                return _isKnown;
            }
        }
    }

    /// <summary>How many requests may still be sent today, the ones never used and those to be kept aside left out.</summary>
    public int Spendable(int keep)
    {
        lock (_lock)
        {
            StartDay();
            return _isKnown && _remaining is { } remaining ? Math.Max(0, remaining - keepUnused - keep) : 0;
        }
    }

    /// <summary>For asking the count itself, which the site doesn't count.</summary>
    public bool TryTakeForCount()
    {
        lock (_lock)
        {
            var now = StartDay();
            return now >= _pausedUntil && now.TimeOfDay >= SettleAfterMidnight && _minute.TryTake();
        }
    }

    /// <summary>Counts the request before it is sent: one that gets no answer may have been counted there as well.</summary>
    /// <param name="keep">How many must be left afterwards for something more important.</param>
    /// <returns>False if the request must not be sent now.</returns>
    public bool TryTake(int keep)
    {
        lock (_lock)
        {
            if (StartDay() < _pausedUntil || !_isKnown || _remaining - keepUnused - keep < 1 || !_minute.TryTake())
            {
                return false;
            }

            _remaining--;
            return true;
        }
    }

    /// <summary>The site's own count, asked for.</summary>
    public void Learn(int used, int limit)
    {
        lock (_lock)
        {
            StartDay();
            var remaining = Math.Max(0, limit - used);
            _remaining = _remaining is { } own ? Math.Min(own, remaining) : remaining;
            _isKnown = true;
        }
    }

    /// <summary>What an answer says beside its content. Only ever lowers the count.</summary>
    /// <param name="today">Requests left today; null if it doesn't say.</param>
    /// <param name="thisMinute">Requests left this minute; null if it doesn't say.</param>
    public void Learn(int? today, int? thisMinute)
    {
        lock (_lock)
        {
            StartDay();
            if (today >= 0 && today < _remaining)
            {
                _remaining = today;
            }
        }

        if (thisMinute <= 0)
        {
            PauseFor(TimeSpan.FromMinutes(1));
        }
    }

    /// <summary>The site says that today's requests are used up.</summary>
    public void UsedUp()
    {
        lock (_lock)
        {
            StartDay();
            _remaining = 0;
        }
    }

    /// <summary>Nothing is sent for so long. A longer pause already begun stays.</summary>
    public void PauseFor(TimeSpan time)
    {
        lock (_lock)
        {
            var until = timeProvider.GetUtcNow() + (time > LongestPause ? LongestPause : time);
            _pausedUntil = until > _pausedUntil ? until : _pausedUntil;
        }
    }

    /// <summary>The site doesn't accept the key or the account. Afterwards the count is asked first, which costs nothing.</summary>
    public void Refused()
    {
        PauseFor(PauseWhenRefused);
        lock (_lock)
        {
            _isKnown = false;
        }
    }

    private DateTimeOffset StartDay()
    {
        var now = timeProvider.GetUtcNow().ToUniversalTime();
        var today = DateOnly.FromDateTime(now.DateTime);
        if (today != _day)
        {
            _day = today;
            _remaining = null;
            _isKnown = false;
        }

        return now;
    }
}
