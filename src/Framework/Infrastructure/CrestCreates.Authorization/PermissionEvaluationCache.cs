using System.Collections.Concurrent;
using CrestCreates.Core.Abstractions.Identity;

namespace CrestCreates.Authorization;

/// <summary>
/// Process-local cache of evaluated effective permission sets. Entries are bounded by the
/// nearest contributing grant expiry, cleared wholesale on local grant/revoke/purge writes, and
/// never consulted after a cache epoch bump. Cross-instance revocation observation delay is a
/// declared boundary of read-through evaluation over the directory store.
/// </summary>
public sealed class PermissionEvaluationCache
{
    public static readonly TimeSpan DefaultEntryLifetime = TimeSpan.FromSeconds(30);

    private readonly ConcurrentDictionary<string, CacheEntry> _entries = new(StringComparer.Ordinal);
    private long _epoch;

    public long Epoch => Interlocked.Read(ref _epoch);

    public bool TryGet(
        long epoch,
        string key,
        DateTimeOffset utcNow,
        out IReadOnlyList<PermissionName> permissions)
    {
        permissions = Array.Empty<PermissionName>();

        if (!_entries.TryGetValue(key, out var entry))
        {
            return false;
        }

        if (entry.Epoch != epoch || entry.ExpiresAt <= utcNow)
        {
            _entries.TryRemove(key, out _);
            return false;
        }

        permissions = entry.Permissions;
        return true;
    }

    public void Set(
        long epoch,
        string key,
        IReadOnlyList<PermissionName> permissions,
        DateTimeOffset expiresAt)
    {
        // A write that invalidated the cache while this read was in flight must not resurrect
        // the pre-invalidation result.
        if (epoch != Epoch)
        {
            return;
        }

        _entries[key] = new CacheEntry(epoch, permissions, expiresAt);
    }

    public void InvalidateAll()
    {
        Interlocked.Increment(ref _epoch);
        _entries.Clear();
    }

    private sealed record CacheEntry(
        long Epoch,
        IReadOnlyList<PermissionName> Permissions,
        DateTimeOffset ExpiresAt);
}
