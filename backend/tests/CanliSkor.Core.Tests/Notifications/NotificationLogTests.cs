using CanliSkor.Core.Notifications;

namespace CanliSkor.Core.Tests.Notifications;

public class NotificationLogTests
{
    private static readonly DateTimeOffset Now = new(2026, 10, 9, 16, 0, 0, TimeSpan.Zero);

    private readonly NotificationLog _log = new();

    [Fact]
    public void Only_those_a_notification_has_not_reached_are_left()
    {
        var (first, second) = (Somebody(), Somebody());
        Assert.Equal([first, second], _log.NotSentTo("event:1", [first, second]));

        _log.MarkSent("event:1", first.Id, Now);

        Assert.Equal([second], _log.NotSentTo("event:1", [first, second]));
        Assert.Equal([first, second], _log.NotSentTo("event:2", [first, second]));
    }

    [Fact]
    public void A_day_later_it_is_forgotten()
    {
        var one = Somebody();
        _log.MarkSent("event:1", one.Id, Now);

        _log.ForgetOld(Now.AddHours(24));
        Assert.Empty(_log.NotSentTo("event:1", [one]));

        _log.ForgetOld(Now.AddHours(25));
        Assert.Single(_log.NotSentTo("event:1", [one]));
    }

    [Fact]
    public void There_is_a_most_of_it_and_the_oldest_goes_first()
    {
        var one = Somebody();
        _log.MarkSent("oldest", one.Id, Now);
        _log.MarkSent("older", one.Id, Now.AddMinutes(1));
        // 60 goals with 10 000 followers each: more than there is room for.
        for (var goal = 0; goal < 60; goal++)
        {
            for (var i = 0; i < 10_000; i++)
            {
                _log.MarkSent($"event:{goal}", Guid.NewGuid(), Now.AddMinutes(2 + goal));
            }

            _log.MarkSent($"event:{goal}", one.Id, Now.AddMinutes(2 + goal));
        }

        Assert.Single(_log.NotSentTo("oldest", [one]));
        Assert.Single(_log.NotSentTo("older", [one]));
        Assert.Empty(_log.NotSentTo("event:59", [one]));
        Assert.Empty(_log.NotSentTo("event:20", [one]));
    }

    [Fact]
    public async Task Sixteen_at_once_lose_nothing()
    {
        var everyone = Enumerable.Range(0, 5_000).Select(_ => Somebody()).ToList();

        await Parallel.ForEachAsync(everyone, new ParallelOptions { MaxDegreeOfParallelism = 16 }, (subscriber, _) =>
        {
            _log.MarkSent("event:1", subscriber.Id, Now);
            return ValueTask.CompletedTask;
        });

        Assert.Empty(_log.NotSentTo("event:1", everyone));
    }

    private static PushSubscriber Somebody() =>
        new("https://fcm.googleapis.com/x", "k", "a", "tr", new HashSet<string>(), new HashSet<string>(), true, true) { Id = Guid.NewGuid() };
}
