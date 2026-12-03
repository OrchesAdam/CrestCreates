using Microsoft.Extensions.Caching.Memory;
using CrestCreates.Core.Abstractions.Identity;

namespace CrestCreates.Authorization;

/// <summary>
/// Process-local cache of evaluated effective permission sets. Entries are bounded by the
/// nearest contributing grant expiry, cleared wholesale on local grant/revoke/purge writes, and
/// never consulted after a cache epoch bump. Cross-instance revocation observation delay is a
/// declared boundary of read-through evaluation over the directory store.
/// </summary>
public sealed class PermissionEvaluationCache : IDisposable
{
    public static readonly TimeSpan DefaultEntryLifetime = TimeSpan.FromSeconds(30);

    private readonly Lock _gate = new();
    private readonly MemoryCache _entries = new(new MemoryCacheOptions { SizeLimit = 4096 });
    private long _epoch;

    public long Epoch => Interlocked.Read(ref _epoch);

    public bool TryGet(
        long epoch,
        string key,
        DateTimeOffset utcNow,
        out IReadOnlyList<PermissionName> permissions)
    {
        lock (_gate)
        {
            if (epoch == _epoch && _entries.TryGetValue<CacheEntry>(key, out var entry) &&
                entry is not null && entry.ExpiresAt > utcNow)
            {
                permissions = entry.Permissions;
                return true;
            }
        }

        permissions = Array.Empty<PermissionName>();
        return false;
    }

    public void Set(
        long epoch,
        string key,
        IReadOnlyList<PermissionName> permissions,
        DateTimeOffset utcNow,
        DateTimeOffset expiresAt)
    {
        lock (_gate)
        {
            // A read started before a revocation cannot populate the current epoch.
            if (epoch == _epoch && expiresAt > utcNow)
            {
                _entries.Set(key, new CacheEntry(permissions, expiresAt), new MemoryCacheEntryOptions
                {
                    AbsoluteExpirationRelativeToNow = expiresAt - utcNow,
                    Size = 1
                });
            }
        }
    }

    public void InvalidateAll()
    {
        lock (_gate)
        {
            Interlocked.Increment(ref _epoch);
            _entries.Clear();
        }
    }

    public void Dispose() => _entries.Dispose();

    private sealed record CacheEntry(
        IReadOnlyList<PermissionName> Permissions,
        DateTimeOffset ExpiresAt);
}
