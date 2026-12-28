using CanliSkor.Core.Abstractions;
using CanliSkor.Core.Domain;
using CanliSkor.Core.Security;

namespace CanliSkor.Core.Notifications;

/// <summary>
/// The browsers and phones to notify. The notifier reads them from memory; every change is also written to the
/// store, and after a restart <see cref="LoadAsync"/> brings them back, so nobody has to open the site again to
/// stay subscribed.
/// <para>
/// A subscription belongs to whoever holds its secret, which is made here and told once. Neither its id, nor the
/// device id, nor the push address is proof of anything: they can be known to others.
/// </para>
/// <para>
/// What couldn't be written is kept as pending and written by <see cref="FlushPendingAsync"/>; the caller is told
/// so rather than that all is well.
/// </para>
/// <para>
/// An account's subscription never turns into a visitor's or another account's: whoever uses the browser next gets a
/// new one, under a new id. So nothing chosen in an account can reach somebody else, and signing out finds exactly
/// what it has to end.
/// </para>
/// </summary>
public sealed class PushSubscriberRegistry : IDisposable
{
    /// <summary>A bound on memory, far above what the site sees; beyond it new browsers are turned away.</summary>
    public const int MaxSubscribers = 10_000;

    /// <summary>How long a request waits for the database's turn; past that the write is left to the next flush.</summary>
    private static readonly TimeSpan WriteTurn = TimeSpan.FromSeconds(5);

    /// <summary>A visit that changes nothing is written down this often at most, so it hardly ever costs a write.</summary>
    private static readonly TimeSpan SeenStep = TimeSpan.FromDays(7);

    private readonly IPushSubscriberStore _store;
    private readonly TimeProvider _timeProvider;
    private readonly NotificationSignal? _signal;
    private readonly PushTokenClaims _claims;

    // The maps, the index and the pending removals change together, under this lock. Nothing is awaited while it is held.
    private readonly Lock _lock = new();
    private readonly Dictionary<Guid, Entry> _byId = [];
    private readonly Dictionary<string, Guid> _byEndpoint = new(StringComparer.Ordinal);
    private readonly FollowerIndex _followers = new();
    private readonly HashSet<Guid> _removals = [];
    private long _turn;

    // One write at a time, each writing what memory says at that moment, so an older state never lands on a newer one.
    private readonly SemaphoreSlim _writing = new(1, 1);
    private readonly TaskCompletionSource _loaded = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <param name="signal">
    /// Raised when somebody follows something else than before. The notifier then looks at once how a match stands that is
    /// in play: from there on it can tell what is new. A goal before its first look is taken for an old one.
    /// </param>
    public PushSubscriberRegistry(IPushSubscriberStore store, TimeProvider timeProvider, NotificationSignal? signal = null)
    {
        _store = store;
        _timeProvider = timeProvider;
        _signal = signal;
        _claims = new PushTokenClaims(timeProvider);
        if (!store.IsPersistent)
        {
            _loaded.SetResult();
        }
    }

    /// <summary>True once the stored subscribers are here. Before that an unknown id may just not be loaded yet.</summary>
    public bool IsLoaded => _loaded.Task.IsCompleted;

    public bool HasPending
    {
        get
        {
            lock (_lock)
            {
                return _removals.Count > 0 || _byId.Values.Any(entry => !entry.Stored);
            }
        }
    }

    public bool IsEmpty
    {
        get
        {
            lock (_lock)
            {
                return _byId.Count == 0;
            }
        }
    }

    /// <summary>How many teams, matches and players anybody follows: what the index takes up.</summary>
    internal int FollowedCount
    {
        get
        {
            lock (_lock)
            {
                return _followers.Count;
            }
        }
    }

    /// <summary>Whom something that happens in this match is for: see <see cref="PushSubscriber.Follows"/>.</summary>
    public List<PushSubscriber> FollowersOf(Match match)
    {
        lock (_lock)
        {
            return [.. _followers.Of(match).Select(id => _byId[id].Subscriber).Where(subscriber => subscriber.Follows(match))];
        }
    }

    /// <summary>False: nothing about players needs looking up at all.</summary>
    public bool AnyPlayerFollowed
    {
        get
        {
            lock (_lock)
            {
                return _followers.HasPlayers;
            }
        }
    }

    /// <summary>Whom something about this player in this match is for: see <see cref="PushSubscriber.Wants"/>.</summary>
    /// <param name="alert">What it is; with several, whoever wants one of them.</param>
    public List<PushSubscriber> FollowersOf(string playerId, PlayerAlerts alert, Match match)
    {
        lock (_lock)
        {
            return [.. _followers.OfPlayer(playerId).Select(id => _byId[id].Subscriber).Where(subscriber => subscriber.Wants(alert, playerId, match))];
        }
    }

    /// <summary>Whether anybody wants to hear one of these things about one of these players.</summary>
    public bool AnyoneWants(PlayerAlerts alert, IEnumerable<string> playerIds, Match match)
    {
        lock (_lock)
        {
            return _followers.HasPlayers
                && playerIds.Any(playerId => _followers.OfPlayer(playerId).Any(id => _byId[id].Subscriber.Wants(alert, playerId, match)));
        }
    }

    public IReadOnlyList<PushSubscriber> All()
    {
        lock (_lock)
        {
            return [.. _byId.Values.Select(entry => entry.Subscriber)];
        }
    }

    /// <summary>Waits for the stored subscribers, which arrive moments after a start.</summary>
    /// <returns>False if they aren't here in time.</returns>
    public async Task<bool> WaitUntilLoadedAsync(TimeSpan patience, CancellationToken cancellationToken = default)
    {
        if (IsLoaded)
        {
            return true;
        }

        await Task.WhenAny(_loaded.Task, Task.Delay(patience, cancellationToken));
        cancellationToken.ThrowIfCancellationRequested();
        return IsLoaded;
    }

    /// <summary>
    /// Registers a browser that has no secret (yet, or any more). Its subscription's own keys are the proof: the
    /// browser made them and gives them to this site only. So a subscription that is known already is handed over,
    /// under the same id and with a new secret, to whoever has the same keys, and to nobody else. That is also how
    /// subscriptions from before there were secrets get theirs.
    /// </summary>
    public async Task<PushRegistration> RegisterAsync(PushSubscriber wanted, CancellationToken cancellationToken = default)
    {
        if (wanted.Channel != PushChannel.Web)
        {
            throw new ArgumentException("A Firebase token has to be claimed first.", nameof(wanted));
        }

        var secret = OpaqueToken.Create();
        Guid id;
        lock (_lock)
        {
            var known = Find(wanted.Endpoint);
            if (known is not null && !known.Subscriber.HasSameKeys(wanted))
            {
                return PushRegistration.Refused(PushRegistrationStatus.Conflict);
            }

            if (known is null && _byId.Count >= MaxSubscribers)
            {
                return PushRegistration.Refused(PushRegistrationStatus.Full);
            }

            id = known is { Subscriber.AccountId: null } ? known.Subscriber.Id : Guid.NewGuid();
            Put(wanted with { Id = id, SecretHash = OpaqueToken.Hash(secret), LastSeenAt = _timeProvider.GetUtcNow() });
        }

        return new PushRegistration(PushRegistrationStatus.Accepted, id, secret, await StoreAsync(id, cancellationToken));
    }

    /// <summary>
    /// Starts the registration of a Firebase token. The claim must go to the phone itself, never into the answer
    /// to whoever asked; <see cref="UpdateAsync"/> with its secret completes it.
    /// </summary>
    /// <returns>Null while an earlier claim for it is still on its way.</returns>
    public PushClaim? OpenClaim(string token)
    {
        Guid id;
        lock (_lock)
        {
            id = Find(token) is { Subscriber.AccountId: null } known ? known.Subscriber.Id : Guid.NewGuid();
        }

        return _claims.Open(token, id);
    }

    public void WithdrawClaim(string token) => _claims.Withdraw(token);

    /// <summary>
    /// Whether this is the subscription's secret and <paramref name="accountId"/> may have it: it is a visitor's or
    /// that account's already.
    /// </summary>
    public bool CanBelongTo(Guid accountId, Guid id, string? secret)
    {
        lock (_lock)
        {
            return _byId.GetValueOrDefault(id) is { } known
                && OpaqueToken.Matches(secret, known.Subscriber.SecretHash)
                && (known.Subscriber.AccountId is null || known.Subscriber.AccountId == accountId);
        }
    }

    /// <summary>Replaces what the owner of <paramref name="id"/> wants, and for a browser also where it is reached.</summary>
    public async Task<PushRegistration> UpdateAsync(
        Guid id, string? secret, PushSubscriber wanted, CancellationToken cancellationToken = default)
    {
        lock (_lock)
        {
            var known = _byId.GetValueOrDefault(id);
            var isOwner = known is not null
                && OpaqueToken.Matches(secret, known.Subscriber.SecretHash)
                && (known.Subscriber.AccountId is null || known.Subscriber.AccountId == wanted.AccountId);
            var there = Find(wanted.Endpoint);

            if (wanted.Channel == PushChannel.Fcm && (!isOwner || known!.Subscriber.Endpoint != wanted.Endpoint))
            {
                // A token this secret doesn't stand for yet: only the phone's own message proves it.
                if (!_claims.Redeem(wanted.Endpoint, id, secret))
                {
                    return PushRegistration.Refused(isOwner ? PushRegistrationStatus.Conflict : PushRegistrationStatus.Unknown);
                }

                if (known is null && there is null && _byId.Count >= MaxSubscribers)
                {
                    return PushRegistration.Refused(PushRegistrationStatus.Full);
                }
            }
            else if (!isOwner)
            {
                return PushRegistration.Refused(PushRegistrationStatus.Unknown);
            }
            else if (known!.Subscriber.Channel != wanted.Channel
                || (there is not null && there.Subscriber.Id != id && !there.Subscriber.HasSameKeys(wanted)))
            {
                return PushRegistration.Refused(PushRegistrationStatus.Conflict);
            }

            var updated = wanted with { Id = id, SecretHash = OpaqueToken.Hash(secret!), LastSeenAt = _timeProvider.GetUtcNow() };
            if (known?.Subscriber is { AccountId: not null } before)
            {
                // Those are the account's, see SetWishes; a device only says how it is reached.
                updated = updated with { TeamIds = before.TeamIds, MatchIds = before.MatchIds, MutedMatchIds = before.MutedMatchIds, Players = before.Players };
            }

            // The browser repeats itself on every visit; nothing new costs no write.
            if (known is { Stored: true } && known.Subscriber.SameAs(updated) && updated.LastSeenAt - known.Subscriber.LastSeenAt < SeenStep)
            {
                return new PushRegistration(PushRegistrationStatus.Accepted, id, null, StorageOf(stored: true));
            }

            Put(updated);
        }

        return new PushRegistration(PushRegistrationStatus.Accepted, id, null, await StoreAsync(id, cancellationToken));
    }

    /// <summary>Whether any device of the account is notified.</summary>
    public bool HasDevicesOf(Guid accountId)
    {
        lock (_lock)
        {
            return _byId.Values.Any(entry => entry.Subscriber.AccountId == accountId);
        }
    }

    /// <summary>To be called before reading what an account wants; see <see cref="SetWishes"/>.</summary>
    public long NextTurn() => Interlocked.Increment(ref _turn);

    /// <summary>
    /// Has all of the account's devices notified about what it wants now. In memory only: the account's own tables
    /// have it already, and after a restart the store reads it from there.
    /// </summary>
    /// <param name="turn">From before the wishes were read. Of two that were read at once, the later one stays.</param>
    public void SetWishes(Guid accountId, AccountWishes wishes, long turn)
    {
        lock (_lock)
        {
            foreach (var entry in _byId.Values.Where(entry => entry.Subscriber.AccountId == accountId && entry.WishesTurn < turn).ToList())
            {
                Set(entry with
                {
                    WishesTurn = turn,
                    Subscriber = entry.Subscriber with
                    {
                        TeamIds = wishes.TeamIds,
                        MatchIds = wishes.MatchIds,
                        MutedMatchIds = wishes.MutedMatchIds,
                        Players = wishes.Players,
                        Language = wishes.Language ?? entry.Subscriber.Language,
                    },
                });
            }
        }
    }

    /// <summary>Somebody signed out on this device: what is notified there for the account ends.</summary>
    public Task ForgetDeviceAsync(Guid accountId, Guid deviceId, CancellationToken cancellationToken = default) =>
        ForgetAsync(subscriber => subscriber.AccountId == accountId && subscriber.Id == deviceId, cancellationToken);

    /// <summary>The same for all of the account's devices.</summary>
    public Task ForgetAccountAsync(Guid accountId, Guid? exceptDeviceId, CancellationToken cancellationToken = default) =>
        ForgetAsync(subscriber => subscriber.AccountId == accountId && subscriber.Id != exceptDeviceId, cancellationToken);

    private async Task ForgetAsync(Func<PushSubscriber, bool> which, CancellationToken cancellationToken)
    {
        List<PushSubscriber> gone;
        lock (_lock)
        {
            gone = [.. _byId.Values.Select(entry => entry.Subscriber).Where(which)];
            gone.ForEach(Drop);
        }

        foreach (var subscriber in gone)
        {
            await StoreAsync(subscriber.Id, cancellationToken);
        }
    }

    /// <summary>The owner no longer wants to be notified.</summary>
    /// <returns>Null if there is no such subscription, or the secret isn't its.</returns>
    public async Task<PushStorage?> RemoveAsync(Guid id, string? secret, CancellationToken cancellationToken = default)
    {
        lock (_lock)
        {
            if (!_byId.TryGetValue(id, out var known) || !OpaqueToken.Matches(secret, known.Subscriber.SecretHash))
            {
                return null;
            }

            Drop(known.Subscriber);
        }

        return await StoreAsync(id, cancellationToken);
    }

    /// <summary>
    /// The push service said this subscription is gone. Only if it is still the one that was tried: the browser may
    /// have come back with a new address in the meantime.
    /// </summary>
    public async Task ForgetAsync(PushSubscriber subscriber, CancellationToken cancellationToken = default)
    {
        lock (_lock)
        {
            if (!_byId.TryGetValue(subscriber.Id, out var known) || known.Subscriber.Endpoint != subscriber.Endpoint)
            {
                return;
            }

            Drop(known.Subscriber);
        }

        await StoreAsync(subscriber.Id, cancellationToken);
    }

    /// <summary>Forgets whoever hasn't been here since <paramref name="before"/>: a phone given away, a browser no longer used.</summary>
    /// <returns>How many that were.</returns>
    public async Task<int> ForgetUnseenAsync(DateTimeOffset before, CancellationToken cancellationToken = default)
    {
        List<PushSubscriber> unseen;
        lock (_lock)
        {
            unseen = [.. _byId.Values.Select(entry => entry.Subscriber).Where(subscriber => subscriber.LastSeenAt < before)];
        }

        foreach (var subscriber in unseen)
        {
            await ForgetAsync(subscriber, cancellationToken);
        }

        return unseen.Count;
    }

    /// <summary>
    /// Brings back the stored subscribers. Whoever registered in the meantime wins if it proved to be the same
    /// subscriber; otherwise the stored one does.
    /// </summary>
    /// <returns>How many were stored; null if the store couldn't be read.</returns>
    public async Task<int?> LoadAsync(CancellationToken cancellationToken = default)
    {
        var stored = await _store.LoadAllAsync(cancellationToken);
        if (stored is null)
        {
            return null;
        }

        lock (_lock)
        {
            foreach (var subscriber in stored)
            {
                if (Find(subscriber.Endpoint) is { } since)
                {
                    // A phone has proved its token by now; a browser has if it knew the keys.
                    if (since.Subscriber.Channel == PushChannel.Fcm || since.Subscriber.HasSameKeys(subscriber))
                    {
                        continue;
                    }

                    Unset(since.Subscriber.Id);
                }

                Set(new Entry(subscriber, Stored: true));
                _byEndpoint[subscriber.Endpoint] = subscriber.Id;
            }
        }

        _loaded.TrySetResult();
        return stored.Count;
    }

    /// <summary>Writes what couldn't be written before.</summary>
    /// <returns>False if something is still pending.</returns>
    public async Task<bool> FlushPendingAsync(CancellationToken cancellationToken = default)
    {
        List<Guid> pending;
        lock (_lock)
        {
            pending = [.. _removals, .. _byId.Values.Where(entry => !entry.Stored).Select(entry => entry.Subscriber.Id)];
        }

        foreach (var id in pending)
        {
            // The first failure ends the round: the next ones would only wait for the same database.
            if (await StoreAsync(id, cancellationToken) == PushStorage.Pending)
            {
                return false;
            }
        }

        return true;
    }

    public void Dispose() => _writing.Dispose();

    /// <summary>Brings the store in step with what memory says about this id right now.</summary>
    private async Task<PushStorage> StoreAsync(Guid id, CancellationToken cancellationToken)
    {
        // Writing before the stored ones are known could overwrite somebody who hasn't been asked for proof.
        if (!IsLoaded || !await _writing.WaitAsync(WriteTurn, cancellationToken))
        {
            return PushStorage.Pending;
        }

        try
        {
            Entry? entry;
            lock (_lock)
            {
                entry = _byId.GetValueOrDefault(id);
                if (entry is { Stored: true } || (entry is null && !_removals.Contains(id)))
                {
                    return StorageOf(stored: true);
                }
            }

            var done = entry is null
                ? await _store.RemoveAsync(id, cancellationToken)
                : await _store.SaveAsync(entry.Subscriber, cancellationToken);
            if (!done)
            {
                return PushStorage.Pending;
            }

            lock (_lock)
            {
                if (entry is null)
                {
                    _removals.Remove(id);
                }
                else if (ReferenceEquals(_byId.GetValueOrDefault(id), entry))
                {
                    Set(entry with { Stored = true });
                }
            }

            return StorageOf(stored: true);
        }
        finally
        {
            _writing.Release();
        }
    }

    private PushStorage StorageOf(bool stored) =>
        !_store.IsPersistent ? PushStorage.MemoryOnly : stored ? PushStorage.Stored : PushStorage.Pending;

    private Entry? Find(string endpoint) => _byEndpoint.TryGetValue(endpoint, out var id) ? _byId.GetValueOrDefault(id) : null;

    /// <summary>In memory first: the subscriber is notified even while the store is down.</summary>
    private void Put(PushSubscriber subscriber)
    {
        // The same browser under another id: this one replaces it, so it isn't told everything twice.
        if (Find(subscriber.Endpoint) is { } other && other.Subscriber.Id != subscriber.Id)
        {
            Drop(other.Subscriber);
        }

        if (_byId.TryGetValue(subscriber.Id, out var before))
        {
            _byEndpoint.Remove(before.Subscriber.Endpoint);
        }

        _removals.Remove(subscriber.Id);
        Set(new Entry(subscriber, Stored: false, before?.WishesTurn ?? 0));
        _byEndpoint[subscriber.Endpoint] = subscriber.Id;
    }

    private void Drop(PushSubscriber subscriber)
    {
        Unset(subscriber.Id);
        _byEndpoint.Remove(subscriber.Endpoint);
        _removals.Add(subscriber.Id);
    }

    /// <summary>The only way into <see cref="_byId"/>, so the index always says the same.</summary>
    private void Set(Entry entry)
    {
        var subscriber = entry.Subscriber;
        var before = _byId.GetValueOrDefault(subscriber.Id)?.Subscriber;
        _byId[subscriber.Id] = entry;
        // Mostly only the address or the time of the last visit is new.
        if (before is not null
            && ReferenceEquals(before.TeamIds, subscriber.TeamIds)
            && ReferenceEquals(before.MatchIds, subscriber.MatchIds)
            && ReferenceEquals(before.Players, subscriber.Players))
        {
            return;
        }

        if (before is not null)
        {
            _followers.Remove(before);
        }

        _followers.Add(subscriber);
        _signal?.Raise();
    }

    /// <summary>The only way out of it.</summary>
    private void Unset(Guid id)
    {
        if (_byId.Remove(id, out var entry))
        {
            _followers.Remove(entry.Subscriber);
        }
    }

    /// <param name="Stored">The store has this; false until it is written.</param>
    /// <param name="WishesTurn">When what an account wants was read; 0 for a visitor's.</param>
    private sealed record Entry(PushSubscriber Subscriber, bool Stored, long WishesTurn = 0);
}

public enum PushRegistrationStatus
{
    Accepted,

    /// <summary>No such subscription, or the secret isn't its; which of the two is not said.</summary>
    Unknown,

    /// <summary>The address belongs to another subscription, and this one didn't prove to be the same browser.</summary>
    Conflict,

    /// <summary>No room for another one.</summary>
    Full,
}

public enum PushStorage
{
    /// <summary>In the database: it outlives a restart.</summary>
    Stored,

    /// <summary>In effect, but not written yet; it is tried again until it is.</summary>
    Pending,

    /// <summary>There is no database: a restart forgets it.</summary>
    MemoryOnly,
}

/// <param name="Secret">Only when a new one was made: the one time it is told.</param>
public sealed record PushRegistration(PushRegistrationStatus Status, Guid Id, string? Secret, PushStorage Storage)
{
    internal static PushRegistration Refused(PushRegistrationStatus status) => new(status, Guid.Empty, null, PushStorage.Pending);
}
