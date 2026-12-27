using CanliSkor.Core.Caching;
using Microsoft.Extensions.Time.Testing;

namespace CanliSkor.Core.Tests.Caching;

public class ExpiringMapTests
{
    private readonly FakeTimeProvider _time = new();

    [Fact]
    public void An_entry_is_there_until_its_end_and_then_really_gone()
    {
        var map = new ExpiringMap<string, int>(10, _time);
        map.Set("a", 1, TimeSpan.FromMinutes(1));

        Assert.True(map.TryGet("a", out var value));
        Assert.Equal(1, value);

        _time.Advance(TimeSpan.FromMinutes(1));
        Assert.False(map.TryGet("a", out _));
        Assert.Equal(0, map.Count);
    }

    [Fact]
    public void It_never_holds_more_than_there_is_room_for()
    {
        var map = new ExpiringMap<int, int>(100, _time);
        for (var i = 0; i < 10_000; i++)
        {
            map.Set(i, i, TimeSpan.FromMinutes(1 + (i % 7)));
        }

        Assert.Equal(100, map.Count);
        Assert.True(map.TryGet(9_999, out _));
    }

    [Fact]
    public void When_it_is_full_those_past_their_end_go_first_then_the_one_nearest_to_it()
    {
        var map = new ExpiringMap<string, int>(3, _time);
        map.Set("short", 1, TimeSpan.FromMinutes(1));
        map.Set("long", 2, TimeSpan.FromMinutes(30));
        map.Set("middle", 3, TimeSpan.FromMinutes(10));

        map.Set("new", 4, TimeSpan.FromMinutes(20));
        Assert.False(map.TryGet("short", out _));
        Assert.True(map.TryGet("middle", out _));

        _time.Advance(TimeSpan.FromMinutes(25));
        map.Set("newer", 5, TimeSpan.FromMinutes(1));
        Assert.Equal(2, map.Count);
        Assert.True(map.TryGet("long", out _));
    }

    [Fact]
    public void Setting_a_key_again_takes_no_room_from_others()
    {
        var map = new ExpiringMap<string, int>(2, _time);
        map.Set("a", 1, TimeSpan.FromMinutes(1));
        map.Set("b", 2, TimeSpan.FromMinutes(2));
        map.Set("b", 3, TimeSpan.FromMinutes(5));

        Assert.True(map.TryGet("a", out _));
        Assert.True(map.TryGet("b", out var value));
        Assert.Equal(3, value);
    }
}
