using CanliSkor.Core.Abstractions;
using CanliSkor.Core.Domain;
using Microsoft.Extensions.Caching.Memory;

namespace CanliSkor.Infrastructure.Caching;

/// <summary>
/// A memory cache apart from the football one, with a limit of its own. Entries don't expire: what is stale is still
/// the last known data, and <see cref="Core.Services.Formula1Service"/> decides when to renew it.
/// </summary>
internal sealed class InMemoryFormula1Store : IFormula1Store, IDisposable
{
    /// <summary>In entries, each a few kilobytes: several seasons with all their results.</summary>
    internal const long SizeLimit = 300;

    private readonly MemoryCache _cache = new(new MemoryCacheOptions { SizeLimit = SizeLimit, CompactionPercentage = 0.2 });

    public Timestamped<T>? Get<T>(string key)
        where T : class => _cache.Get<Timestamped<T>>(key);

    public void Set<T>(string key, Timestamped<T> entry, bool keep)
        where T : class => _cache.Set(key, entry, new MemoryCacheEntryOptions
        {
            Size = 1,
            Priority = keep ? CacheItemPriority.High : CacheItemPriority.Low,
        });

    public void Dispose() => _cache.Dispose();
}
