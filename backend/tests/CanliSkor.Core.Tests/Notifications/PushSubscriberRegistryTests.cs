using CanliSkor.Core.Domain;
using CanliSkor.Core.Notifications;
using Microsoft.Extensions.Time.Testing;

namespace CanliSkor.Core.Tests.Notifications;

public class PushSubscriberRegistryTests
{
    private const string Endpoint = "https://fcm.googleapis.com/fcm/send/abc";
    private const string OtherEndpoint = "https://fcm.googleapis.com/fcm/send/other";
    private const string PhoneToken = "dYv3example-token_0123456789:APA91bExampleExampleExample";
    private const string OtherPhoneToken = "eZw4example-token_0123456789:APA91bExampleExampleExample";

    private readonly FakeTimeProvider _time = new();
    private readonly FakePushSubscriberStore _store = new();
    private readonly PushSubscriberRegistry _registry;

    public PushSubscriberRegistryTests() => _registry = Started(_store);

    [Fact]
    public async Task A_new_subscriber_is_stored_with_the_hash_of_its_secret_only()
    {
        var made = await _registry.RegisterAsync(Browser(teamIds: ["432"]));

        Assert.Equal(PushRegistrationStatus.Accepted, made.Status);
        Assert.Equal(PushStorage.Stored, made.Storage);
        var row = _store.Stored[Endpoint];
        Assert.Equal(["432"], row.TeamIds);
        Assert.Equal(made.Id, row.Id);
        Assert.NotNull(made.Secret);
        Assert.NotEqual(made.Secret, row.SecretHash);
    }

    [Fact]
    public async Task A_browser_repeating_itself_costs_no_write_but_a_change_does()
    {
        var made = await _registry.RegisterAsync(Browser(teamIds: ["432", "436"]));

        await _registry.UpdateAsync(made.Id, made.Secret, Browser(teamIds: ["436", "432"]));
        Assert.Equal(1, _store.Saves);

        await _registry.UpdateAsync(made.Id, made.Secret, Browser(teamIds: ["432"]));

        Assert.Equal(2, _store.Saves);
        Assert.Equal(["432"], _store.Stored[Endpoint].TeamIds);
    }

    [Fact]
    public async Task Whoever_follows_something_new_has_the_notifier_look_at_once()
    {
        using var signal = new NotificationSignal();
        var store = new FakePushSubscriberStore();
        using var registry = new PushSubscriberRegistry(store, _time, signal);
        await registry.LoadAsync();
        bool WasRaised() => signal.WaitAsync(TimeSpan.Zero, TimeProvider.System, new CancellationToken(canceled: true)).IsCompletedSuccessfully;
        Assert.False(WasRaised());

        var made = await registry.RegisterAsync(Browser(teamIds: ["432"]));
        Assert.True(WasRaised());

        // A browser repeats itself on every visit; that is no reason to look.
        await registry.UpdateAsync(made.Id, made.Secret, Browser(teamIds: ["432"]));
        Assert.False(WasRaised());

        await registry.UpdateAsync(made.Id, made.Secret, Browser(teamIds: ["432", "436"]));
        Assert.True(WasRaised());

        // After a restart the stored ones come a moment after the first round.
        using var restarted = new PushSubscriberRegistry(store, _time, signal);
        await restarted.LoadAsync();
        Assert.True(WasRaised());
    }

    [Fact]
    public async Task A_visit_that_changes_nothing_is_written_down_once_a_week()
    {
        var made = await _registry.RegisterAsync(Browser(teamIds: ["432"]));

        for (var day = 1; day <= 14; day++)
        {
            _time.Advance(TimeSpan.FromDays(1));
            await _registry.UpdateAsync(made.Id, made.Secret, Browser(teamIds: ["432"]));
        }

        Assert.Equal(3, _store.Saves);
        Assert.Equal(_time.GetUtcNow(), _store.Stored[Endpoint].LastSeenAt);
    }

    [Fact]
    public async Task Whoever_stays_away_is_forgotten_and_nobody_else()
    {
        await _registry.RegisterAsync(Browser(Endpoint));
        _time.Advance(TimeSpan.FromDays(10));
        await _registry.RegisterAsync(Browser(OtherEndpoint));

        Assert.Equal(0, await _registry.ForgetUnseenAsync(_time.GetUtcNow().AddDays(-10)));
        Assert.Equal(1, await _registry.ForgetUnseenAsync(_time.GetUtcNow().AddDays(-9)));

        Assert.Equal(OtherEndpoint, Assert.Single(_registry.All()).Endpoint);
        Assert.Equal([OtherEndpoint], _store.Stored.Keys);
    }

    // Ownership

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not-the-secret")]
    public async Task Without_the_secret_nothing_is_changed_or_removed(string? secret)
    {
        var made = await _registry.RegisterAsync(Browser(teamIds: ["432"], deviceId: "phone-0001"));

        // Knowing the id, the address, the keys and the device id isn't enough here.
        var changed = await _registry.UpdateAsync(made.Id, secret, Browser(teamIds: ["999"], deviceId: "phone-0001"));
        var removed = await _registry.RemoveAsync(made.Id, secret);

        Assert.Equal(PushRegistrationStatus.Unknown, changed.Status);
        Assert.Null(removed);
        Assert.Equal(["432"], Assert.Single(_registry.All()).TeamIds);
    }

    [Fact]
    public async Task One_subscribers_secret_is_no_good_for_another()
    {
        var mine = await _registry.RegisterAsync(Browser());
        var other = await _registry.RegisterAsync(Browser(OtherEndpoint, auth: "other"));

        Assert.Equal(PushRegistrationStatus.Unknown, (await _registry.UpdateAsync(other.Id, mine.Secret, Browser(OtherEndpoint, auth: "other"))).Status);
        Assert.Null(await _registry.RemoveAsync(other.Id, mine.Secret));
        Assert.Equal(2, _registry.All().Count);
    }

    [Fact]
    public async Task A_known_address_with_other_keys_is_refused()
    {
        await _registry.RegisterAsync(Browser(teamIds: ["432"]));

        var claimed = await _registry.RegisterAsync(Browser(teamIds: ["999"], auth: "made-up"));

        Assert.Equal(PushRegistrationStatus.Conflict, claimed.Status);
        Assert.Null(claimed.Secret);
        Assert.Equal(["432"], Assert.Single(_registry.All()).TeamIds);
    }

    [Fact]
    public async Task A_browser_that_lost_its_secret_gets_a_new_one_for_the_same_subscription()
    {
        var before = await _registry.RegisterAsync(Browser());

        var after = await _registry.RegisterAsync(Browser());

        Assert.Equal(before.Id, after.Id);
        Assert.NotEqual(before.Secret, after.Secret);
        Assert.Null(await _registry.RemoveAsync(before.Id, before.Secret));
        Assert.Equal(PushStorage.Stored, await _registry.RemoveAsync(after.Id, after.Secret));
    }

    [Fact]
    public async Task A_subscription_from_before_there_were_secrets_is_handed_to_its_own_browser_only()
    {
        var old = Browser(teamIds: ["432"], deviceId: "phone-0001");
        var registry = Started(_store, old);

        Assert.Equal(PushRegistrationStatus.Conflict, (await registry.RegisterAsync(Browser(auth: "made-up", deviceId: "phone-0001"))).Status);
        Assert.Equal(PushRegistrationStatus.Unknown, (await registry.UpdateAsync(old.Id, "anything", old)).Status);
        Assert.Null(await registry.RemoveAsync(old.Id, null));

        var claimed = await registry.RegisterAsync(Browser(teamIds: ["432"]));

        Assert.Equal(PushRegistrationStatus.Accepted, claimed.Status);
        Assert.Equal(old.Id, claimed.Id);
        Assert.NotNull(_store.Stored[Endpoint].SecretHash);
    }

    [Fact]
    public async Task The_same_device_id_replaces_nobody()
    {
        await _registry.RegisterAsync(Browser(deviceId: "phone-0001"));

        await _registry.RegisterAsync(Browser(OtherEndpoint, auth: "other", deviceId: "phone-0001"));

        Assert.Equal(2, _registry.All().Count);
    }

    [Fact]
    public async Task The_owner_at_a_new_address_replaces_its_old_self()
    {
        var made = await _registry.RegisterAsync(Browser());

        var moved = await _registry.UpdateAsync(made.Id, made.Secret, Browser(OtherEndpoint, auth: "new"));

        Assert.Equal(PushRegistrationStatus.Accepted, moved.Status);
        var only = Assert.Single(_registry.All());
        Assert.Equal((made.Id, OtherEndpoint), (only.Id, only.Endpoint));
        Assert.Equal([OtherEndpoint], _store.Stored.Keys);
    }

    [Fact]
    public async Task The_owner_of_one_cannot_move_onto_the_address_of_another()
    {
        var made = await _registry.RegisterAsync(Browser());
        await _registry.RegisterAsync(Browser(OtherEndpoint, auth: "other"));

        var moved = await _registry.UpdateAsync(made.Id, made.Secret, Browser(OtherEndpoint, auth: "made-up"));

        Assert.Equal(PushRegistrationStatus.Conflict, moved.Status);
        Assert.Equal(2, _registry.All().Count);
    }

    // The Android app: its token proves nothing, the message sent to it does.

    [Fact]
    public async Task A_phone_is_registered_with_the_secret_that_was_sent_to_it()
    {
        var claim = _registry.OpenClaim(PhoneToken)!;
        Assert.Empty(_registry.All());

        Assert.Equal(PushRegistrationStatus.Unknown, (await _registry.UpdateAsync(claim.Id, "guessed", Phone())).Status);
        Assert.Equal(PushRegistrationStatus.Unknown, (await _registry.UpdateAsync(Guid.NewGuid(), claim.Secret, Phone())).Status);
        Assert.Equal(PushRegistrationStatus.Unknown, (await _registry.UpdateAsync(claim.Id, claim.Secret, Phone(OtherPhoneToken))).Status);

        var made = await _registry.UpdateAsync(claim.Id, claim.Secret, Phone());

        Assert.Equal(PushRegistrationStatus.Accepted, made.Status);
        Assert.Equal(PhoneToken, Assert.Single(_registry.All()).Endpoint);
        Assert.Equal(PushStorage.Stored, await _registry.RemoveAsync(claim.Id, claim.Secret));
    }

    [Fact]
    public async Task An_old_phone_keeps_its_subscription_and_everything_in_it_until_it_proves_itself()
    {
        var old = Phone(teamIds: ["432"]);
        var registry = Started(_store, old);

        var claim = registry.OpenClaim(PhoneToken)!;
        Assert.Equal(["432"], Assert.Single(registry.All()).TeamIds);

        await registry.UpdateAsync(claim.Id, claim.Secret, Phone(teamIds: ["436"]));

        var phone = Assert.Single(registry.All());
        Assert.Equal(old.Id, phone.Id);
        Assert.Equal(["436"], phone.TeamIds);
    }

    [Fact]
    public async Task An_owner_cannot_move_onto_a_phone_that_has_not_proved_itself()
    {
        var made = await _registry.RegisterAsync(Browser());
        var claim = _registry.OpenClaim(PhoneToken)!;
        var phone = await _registry.UpdateAsync(claim.Id, claim.Secret, Phone());

        Assert.Equal(PushRegistrationStatus.Conflict, (await _registry.UpdateAsync(made.Id, made.Secret, Phone(OtherPhoneToken))).Status);
        Assert.Equal(PushRegistrationStatus.Conflict, (await _registry.UpdateAsync(phone.Id, claim.Secret, Phone(OtherPhoneToken))).Status);
    }

    [Fact]
    public async Task A_claim_is_not_repeated_at_once_and_does_not_last()
    {
        var first = _registry.OpenClaim(PhoneToken)!;
        Assert.Null(_registry.OpenClaim(PhoneToken));

        _time.Advance(TimeSpan.FromMinutes(11));

        Assert.Equal(PushRegistrationStatus.Unknown, (await _registry.UpdateAsync(first.Id, first.Secret, Phone())).Status);
        Assert.NotNull(_registry.OpenClaim(PhoneToken));
    }

    // The store

    [Fact]
    public async Task With_the_store_down_the_subscriber_is_notified_but_told_that_it_is_pending()
    {
        _store.Down = true;

        var made = await _registry.RegisterAsync(Browser(teamIds: ["432"]));

        Assert.Equal((PushRegistrationStatus.Accepted, PushStorage.Pending), (made.Status, made.Storage));
        Assert.Single(_registry.All());
        Assert.Empty(_store.Stored);
        Assert.True(_registry.HasPending);
        Assert.False(await _registry.FlushPendingAsync());

        _store.Down = false;
        Assert.True(await _registry.FlushPendingAsync());

        Assert.Equal(made.Id, _store.Stored[Endpoint].Id);
        Assert.False(_registry.HasPending);
        Assert.Equal(PushStorage.Stored, (await _registry.UpdateAsync(made.Id, made.Secret, Browser(teamIds: ["432"]))).Storage);
    }

    [Fact]
    public async Task A_removal_the_store_missed_is_made_up_for()
    {
        var made = await _registry.RegisterAsync(Browser());
        _store.Down = true;

        Assert.Equal(PushStorage.Pending, await _registry.RemoveAsync(made.Id, made.Secret));
        Assert.Empty(_registry.All());
        Assert.Single(_store.Stored);

        _store.Down = false;
        await _registry.FlushPendingAsync();

        Assert.Empty(_store.Stored);
    }

    [Fact]
    public async Task What_was_removed_and_made_again_meanwhile_stays()
    {
        var made = await _registry.RegisterAsync(Browser());
        _store.Down = true;
        await _registry.RemoveAsync(made.Id, made.Secret);
        var again = await _registry.RegisterAsync(Browser(teamIds: ["432"]));

        _store.Down = false;
        await _registry.FlushPendingAsync();

        Assert.Equal(again.Id, Assert.Single(_store.Stored.Values).Id);
    }

    [Fact]
    public async Task Without_a_database_nobody_is_told_that_something_was_stored()
    {
        using var registry = new PushSubscriberRegistry(new FakePushSubscriberStore { IsPersistent = false }, _time);

        var made = await registry.RegisterAsync(Browser());

        Assert.Equal(PushStorage.MemoryOnly, made.Storage);
        Assert.Equal(PushStorage.MemoryOnly, (await registry.UpdateAsync(made.Id, made.Secret, Browser())).Storage);
        Assert.Equal(PushStorage.MemoryOnly, await registry.RemoveAsync(made.Id, made.Secret));
    }

    [Fact]
    public async Task After_a_restart_the_same_secret_still_works()
    {
        var made = await _registry.RegisterAsync(Browser(teamIds: ["432"]));

        var restarted = Started(_store);

        Assert.Equal(["432"], Assert.Single(restarted.All()).TeamIds);
        Assert.Equal(PushStorage.Stored, await restarted.RemoveAsync(made.Id, made.Secret));
        Assert.Empty(_store.Stored);
    }

    [Fact]
    public async Task Nothing_is_written_before_the_stored_ones_are_known()
    {
        using var registry = new PushSubscriberRegistry(_store, _time);

        var made = await registry.RegisterAsync(Browser());

        Assert.Equal(PushStorage.Pending, made.Storage);
        Assert.Equal(0, _store.Saves);
        Assert.Single(registry.All());
    }

    [Fact]
    public async Task Whoever_registered_before_the_stored_ones_came_is_kept_if_it_is_the_same_browser()
    {
        _store.Stored[Endpoint] = Browser(language: "en");
        _store.Stored[OtherEndpoint] = Browser(OtherEndpoint, language: "en", auth: "other");
        using var registry = new PushSubscriberRegistry(_store, _time);
        var same = await registry.RegisterAsync(Browser(language: "tr"));
        await registry.RegisterAsync(Browser(OtherEndpoint, language: "tr", auth: "made-up"));

        Assert.Equal(2, await registry.LoadAsync());
        await registry.FlushPendingAsync();

        Assert.Equal(2, registry.All().Count);
        Assert.Equal("tr", _store.Stored[Endpoint].Language);
        Assert.Equal(same.Id, _store.Stored[Endpoint].Id);
        Assert.Equal("en", registry.All().Single(s => s.Endpoint == OtherEndpoint).Language);
    }

    [Fact]
    public async Task Loading_from_a_store_that_is_down_says_so_and_can_be_repeated()
    {
        _store.Stored[Endpoint] = Browser();
        _store.Down = true;
        using var registry = new PushSubscriberRegistry(_store, _time);
        Assert.Null(await registry.LoadAsync());
        Assert.False(await registry.WaitUntilLoadedAsync(TimeSpan.FromMilliseconds(1)));

        _store.Down = false;

        Assert.Equal(1, await registry.LoadAsync());
        Assert.True(await registry.WaitUntilLoadedAsync(TimeSpan.Zero));
    }

    [Fact]
    public async Task One_the_push_service_dropped_is_forgotten_unless_it_has_moved_on()
    {
        var made = await _registry.RegisterAsync(Browser());
        var tried = Assert.Single(_registry.All());
        await _registry.UpdateAsync(made.Id, made.Secret, Browser(OtherEndpoint, auth: "new"));

        await _registry.ForgetAsync(tried);
        Assert.Single(_registry.All());

        await _registry.ForgetAsync(Assert.Single(_registry.All()));

        Assert.Empty(_registry.All());
        Assert.Empty(_store.Stored);
    }

    [Fact]
    public async Task Many_changes_at_once_end_with_the_store_as_memory_has_it()
    {
        var made = await _registry.RegisterAsync(Browser());

        await Task.WhenAll(Enumerable.Range(1, 200).Select(i => Task.Run(() =>
            _registry.UpdateAsync(made.Id, made.Secret, Browser(teamIds: [$"{i}"])))));

        Assert.False(_registry.HasPending);
        Assert.Equal(Assert.Single(_registry.All()).TeamIds, Assert.Single(_store.Stored.Values).TeamIds);
    }

    [Theory]
    [InlineData("https://fcm.googleapis.com:8443/fcm/send/abc")]
    [InlineData("https://user:pass@fcm.googleapis.com/fcm/send/abc")]
    [InlineData("https://fcm.googleapis.com")]
    [InlineData("https://.push.apple.com/token")]
    public void Malformed_push_service_addresses_are_rejected(string endpoint)
    {
        Assert.False(PushSubscriber.IsPushServiceEndpoint(endpoint));
    }

    [Fact]
    public async Task Whom_a_match_is_for_is_always_what_looking_through_everybody_would_say()
    {
        // Whatever happens to subscribers, in any order, over a small world so that it often concerns the same ones.
        var random = new Random(4);
        var accounts = new[] { Guid.NewGuid(), Guid.NewGuid() };
        var made = new Dictionary<string, PushRegistration>();
        var phones = accounts.SelectMany(account => new[] { 1, 2 }.Select(n =>
            Browser($"https://web.push.apple.com/{account:N}{n}") with { AccountId = account })).ToArray();
        var registry = Started(_store, phones);

        for (var step = 0; step < 2_000; step++)
        {
            var endpoint = $"https://fcm.googleapis.com/fcm/send/{random.Next(12)}";
            var wanted = Browser(endpoint, teamIds: Some(random)) with {
                MatchIds = Some(random).ToHashSet(), MutedMatchIds = Some(random).ToHashSet(),
                Players = Some(random).ToDictionary(id => id, _ => (PlayerAlerts)random.Next((int)PlayerAlerts.All + 1)),
            };
            switch (random.Next(5))
            {
                case 0 or 1:
                    made[endpoint] = await registry.RegisterAsync(wanted);
                    break;
                case 2 when made.TryGetValue(endpoint, out var known):
                    await registry.UpdateAsync(known.Id, known.Secret, wanted);
                    break;
                case 3 when made.Remove(endpoint, out var known):
                    await registry.RemoveAsync(known.Id, known.Secret);
                    break;
                case 4:
                    registry.SetWishes(accounts[random.Next(2)], new AccountWishes(wanted.TeamIds, wanted.MatchIds, wanted.MutedMatchIds!, null, wanted.Players), registry.NextTurn());
                    break;
            }

            var match = TestData.Match(MatchStatus.Live, _time.GetUtcNow()) with
            {
                Id = $"{random.Next(6)}",
                HomeTeam = new Team($"{random.Next(6)}", "H", "H", null),
                AwayTeam = new Team($"{random.Next(6)}", "A", "A", null),
            };
            Assert.Equal(
                registry.All().Where(subscriber => subscriber.Follows(match)).Select(subscriber => subscriber.Id).Order(),
                registry.FollowersOf(match).Select(subscriber => subscriber.Id).Order());
            var (player, alert) = ($"{random.Next(6)}", (PlayerAlerts)(1 << random.Next(9)));
            var wants = registry.All().Where(subscriber => subscriber.Wants(alert, player, match)).Select(subscriber => subscriber.Id).Order().ToList();
            Assert.Equal(wants, registry.FollowersOf(player, alert, match).Select(subscriber => subscriber.Id).Order());
            Assert.Equal(wants.Count > 0, registry.AnyoneWants(alert, [player], match));
        }

        await registry.ForgetAccountAsync(accounts[0], exceptDeviceId: null);
        await registry.ForgetAccountAsync(accounts[1], exceptDeviceId: null);
        foreach (var known in made.Values)
        {
            await registry.RemoveAsync(known.Id, known.Secret);
        }

        Assert.True(registry.IsEmpty);
        Assert.Equal(0, registry.FollowedCount);

        static string[] Some(Random random) => [.. Enumerable.Range(0, random.Next(4)).Select(_ => $"{random.Next(6)}").Distinct()];
    }

    [Fact]
    public void What_is_wanted_of_a_player_has_the_same_names_both_ways()
    {
        Assert.Equal(["start", "bench", "on", "goal", "assist", "card", "off", "rating", "best"], PlayerAlertNames.Of(PlayerAlerts.All));
        Assert.Equal(PlayerAlerts.All, PlayerAlertNames.Parse(PlayerAlertNames.Of(PlayerAlerts.All)));
        // A newer page may know more; "all" and "none" are no names either.
        Assert.Equal(PlayerAlerts.Goal, PlayerAlertNames.Parse(["goal", "GOAL", null, "all", "none", "8", "goal"]));
        Assert.Equal(PlayerAlerts.None, PlayerAlertNames.Parse(null));
        // They are in the database: a value never changes.
        Assert.Equal((1, 2, 4, 8, 16, 32, 64, 128, 256), ((int)PlayerAlerts.Start, (int)PlayerAlerts.Bench, (int)PlayerAlerts.On, (int)PlayerAlerts.Goal,
            (int)PlayerAlerts.Assist, (int)PlayerAlerts.Card, (int)PlayerAlerts.Off, (int)PlayerAlerts.Rating, (int)PlayerAlerts.Best));
    }

    [Fact]
    public async Task What_two_changes_at_once_leave_is_what_was_read_last()
    {
        var account = Guid.NewGuid();
        var registry = Started(_store, Browser() with { AccountId = account }, Browser("https://web.push.apple.com/guest", teamIds: ["9"]));

        var (first, second) = (registry.NextTurn(), registry.NextTurn());
        registry.SetWishes(account, Wishes("432", "tr"), second);
        registry.SetWishes(account, Wishes("1", null), first);

        var own = registry.All().Single(s => s.AccountId == account);
        Assert.Equal(["432"], own.TeamIds);
        Assert.Equal("tr", own.Language);
        Assert.Equal(["9"], registry.All().Single(s => s.AccountId is null).TeamIds);
        // Nothing to write: the account's own tables have it.
        Assert.False(registry.HasPending);

        static AccountWishes Wishes(string team, string? language) =>
            new(new HashSet<string> { team }, new HashSet<string>(), new HashSet<string>(), language, new Dictionary<string, PlayerAlerts>());
    }

    [Fact]
    public async Task An_accounts_subscription_is_not_handed_to_a_guest()
    {
        var made = await _registry.RegisterAsync(Browser());
        var account = Guid.NewGuid();
        Assert.True(_registry.CanBelongTo(account, made.Id, made.Secret));
        Assert.False(_registry.CanBelongTo(account, made.Id, "wrong"));
        await _registry.UpdateAsync(made.Id, made.Secret, Browser() with { AccountId = account });

        Assert.False(_registry.CanBelongTo(Guid.NewGuid(), made.Id, made.Secret));
        Assert.Equal(PushRegistrationStatus.Unknown, (await _registry.UpdateAsync(made.Id, made.Secret, Browser())).Status);

        // The same browser without the account: it has the keys, so the address is its, but not the account's subscription.
        var guest = await _registry.RegisterAsync(Browser());
        Assert.NotEqual(made.Id, guest.Id);
        Assert.Null(Assert.Single(_registry.All()).AccountId);
        Assert.Equal(guest.Id, Assert.Single(_store.Stored.Values).Id);
    }

    [Fact]
    public async Task Forgetting_an_account_leaves_everybody_else()
    {
        var (account, other) = (Guid.NewGuid(), Guid.NewGuid());
        PushSubscriber Device(string name, Guid? owner) => Browser($"https://web.push.apple.com/{name}") with { AccountId = owner };
        var (phone, laptop) = (Device("phone", account), Device("laptop", account));
        var registry = Started(_store, phone, laptop, Device("other", other), Device("guest", null));

        await registry.ForgetDeviceAsync(other, phone.Id);
        Assert.Equal(4, registry.All().Count);

        _store.Down = true;
        await registry.ForgetAccountAsync(account, laptop.Id);
        Assert.DoesNotContain(registry.All(), s => s.Id == phone.Id);
        Assert.True(registry.HasPending);

        _store.Down = false;
        await registry.FlushPendingAsync();
        await registry.ForgetAccountAsync(account, null);
        Assert.Equal(2, registry.All().Count);
        Assert.Equal(2, _store.Stored.Count);
    }

    /// <summary>A registry after its start, with the stored ones loaded.</summary>
    private PushSubscriberRegistry Started(FakePushSubscriberStore store, params PushSubscriber[] stored)
    {
        foreach (var subscriber in stored)
        {
            store.Stored[subscriber.Endpoint] = subscriber;
        }

        var registry = new PushSubscriberRegistry(store, _time);
        // The fake store answers at once, so there is nothing to wait for.
        registry.LoadAsync().GetAwaiter().GetResult();
        return registry;
    }

    private static PushSubscriber Browser(
        string endpoint = Endpoint, string[]? teamIds = null, string language = "en", string auth = "auth", string? deviceId = null) =>
        new(endpoint, "p256dh", auth, language, new HashSet<string>(teamIds ?? []), new HashSet<string>(), true, true, DeviceId: deviceId);

    private static PushSubscriber Phone(string token = PhoneToken, string[]? teamIds = null) =>
        new(token, "", "", "en", new HashSet<string>(teamIds ?? []), new HashSet<string>(), true, true, PushChannel.Fcm);
}
