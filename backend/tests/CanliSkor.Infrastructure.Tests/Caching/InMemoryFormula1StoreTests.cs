using CanliSkor.Core.Domain;
using CanliSkor.Infrastructure.Caching;

namespace CanliSkor.Infrastructure.Tests.Caching;

public class InMemoryFormula1StoreTests
{
    [Fact]
    public async Task Old_results_make_room_and_the_current_season_stays()
    {
        using var store = new InMemoryFormula1Store();
        store.Set("current", Entry(), keep: true);

        for (var i = 0; i < InMemoryFormula1Store.SizeLimit * 2; i++)
        {
            store.Set($"old:{i}", Entry(), keep: false);
        }

        // Room is made in the background; after that there is place for new entries again.
        for (var i = 0; store.Get<string>("new") is null; i++)
        {
            Assert.True(i < 200, "The full store never took a new entry.");
            await Task.Delay(25);
            store.Set("new", Entry(), keep: false);
        }

        Assert.NotNull(store.Get<string>("current"));
    }

    private static Timestamped<string> Entry() => new("value", DateTimeOffset.UnixEpoch);
}
