using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;

namespace MusicHoarder.Api.Spotify;

public sealed record SpotifyCollectionSnapshot(
    IReadOnlyList<SpotifyTrackItem> Items,
    bool IsComplete,
    string? SnapshotId,
    bool IsUnchanged = false,
    int Total = 0,
    string? AccountRevision = null);

/// <summary>
/// Shares bounded, owner-scoped collection reads between the wishlist, library comparison and export jobs.
/// Partial pages survive a rate limit in this process and are never returned as a complete snapshot.
/// </summary>
public sealed class SpotifyCollectionReadService(ISpotifyApiService spotify, TimeProvider time)
{
    private static readonly TimeSpan VersionedCompleteTtl = TimeSpan.FromMinutes(30);
    private static readonly TimeSpan VersionlessCompleteTtl = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan PartialTtl = TimeSpan.FromHours(4);
    private const int MaxEntries = 64;
    private const int MaxCachedTracks = 5_000;
    private readonly ConcurrentDictionary<string, Entry> entries = new(StringComparer.Ordinal);
    // References include callers waiting to enter, so removal cannot split one key across two gates.
    private readonly Dictionary<string, ReadGate> gates = new(StringComparer.Ordinal);
    private readonly object gatesLock = new();

    public async Task<SpotifyCollectionSnapshot> ReadLikedSongsAsync(Guid ownerId, CancellationToken ct = default)
    {
        var (key, revision) = await KeyAsync(ownerId, "liked", ct);
        return await ReadAsync(key, revision, null,
            async (offset, token) => { var p = await spotify.GetLikedSongsAsync(offset, 50, token); return (p.Items, p.Total, p.Offset + p.Limit); },
            null, null, ct);
    }

    public async Task<SpotifyCollectionSnapshot> ReadLikedSongsPageAsync(Guid ownerId, int maxPages, CancellationToken ct = default)
    {
        var (key, revision) = await KeyAsync(ownerId, "liked", ct);
        return await ReadAsync(key, revision, null,
            async (offset, token) => { var p = await spotify.GetLikedSongsAsync(offset, 50, token); return (p.Items, p.Total, p.Offset + p.Limit); },
            maxPages, null, ct);
    }

    public Task<SpotifyCollectionSnapshot> ReadPlaylistAsync(Guid ownerId, string playlistId, CancellationToken ct = default) =>
        ReadPlaylistAsync(ownerId, playlistId, null, ct);

    public async Task<SpotifyCollectionSnapshot> ReadPlaylistAsync(Guid ownerId, string playlistId, string? knownSnapshotFingerprint, CancellationToken ct = default)
    {
        var (key, revision) = await KeyAsync(ownerId, "playlist:" + playlistId, ct);
        return await ReadAsync(key, revision,
            async token => (await spotify.GetPlaylistAsync(playlistId, token)).Playlist?.SnapshotId,
            async (offset, token) => { var p = await spotify.GetPlaylistTracksAsync(playlistId, offset, 50, token); return (p.Items, p.Total, p.Offset + p.Limit); },
            null, knownSnapshotFingerprint, ct);
    }

    public async Task<SpotifyCollectionSnapshot> ReadPlaylistPageAsync(Guid ownerId, string playlistId, int maxPages, CancellationToken ct = default)
    {
        var (key, revision) = await KeyAsync(ownerId, "playlist:" + playlistId, ct);
        return await ReadAsync(key, revision,
            async token => (await spotify.GetPlaylistAsync(playlistId, token)).Playlist?.SnapshotId,
            async (offset, token) => { var p = await spotify.GetPlaylistTracksAsync(playlistId, offset, 50, token); return (p.Items, p.Total, p.Offset + p.Limit); },
            maxPages, null, ct);
    }

    public static string? SnapshotFingerprint(string? accountRevision, string? snapshotId)
    {
        if (string.IsNullOrWhiteSpace(accountRevision) || string.IsNullOrWhiteSpace(snapshotId)) return null;
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(accountRevision + "|" + snapshotId));
        return Convert.ToHexString(bytes);
    }

    public void InvalidateOwner(Guid ownerId)
    {
        var prefix = ownerId.ToString("N") + ":";
        foreach (var key in entries.Keys.Where(k => k.StartsWith(prefix, StringComparison.Ordinal)))
            entries.TryRemove(key, out _);
    }

    /// <summary>Rechecks the identity captured by a returned snapshot immediately before a consumer publishes it.</summary>
    public async Task<bool> IsSnapshotCurrentAsync(SpotifyCollectionSnapshot snapshot, CancellationToken ct = default)
    {
        return await IsAccountRevisionCurrentAsync(snapshot.AccountRevision, ct);
    }

    public async Task<bool> IsAccountRevisionCurrentAsync(string? expected, CancellationToken ct = default) =>
        expected is not null
        && string.Equals(await spotify.GetAccountRevisionAsync(ct), expected, StringComparison.Ordinal);

    /// <summary>Returns only this owner's resumable collection work; no remote Spotify calls are made.</summary>
    public SpotifyCollectionReadHealth GetHealth(Guid ownerId, string? accountRevision)
    {
        if (string.IsNullOrEmpty(accountRevision)) return new(0, null);
        var now = time.GetUtcNow();
        var prefix = ownerId.ToString("N") + ":" + accountRevision + ":";
        var deferred = entries
            .Where(pair => pair.Key.StartsWith(prefix, StringComparison.Ordinal))
            .Select(pair => pair.Value)
            .Where(entry => entry.NextEligibleAt is not null && entry.ExpiresAt > now)
            .ToArray();

        return new SpotifyCollectionReadHealth(
            deferred.Length,
            deferred.Length == 0 ? null : deferred.Min(entry => entry.NextEligibleAt));
    }

    private async Task<SpotifyCollectionSnapshot> ReadAsync(
        string key,
        string? accountRevision,
        Func<CancellationToken, Task<string?>>? readVersion,
        Func<int, CancellationToken, Task<(IReadOnlyList<SpotifyTrackItem> Items, int Total, int NextOffset)>> readPage,
        int? maxPages,
        string? knownSnapshotId,
        CancellationToken ct)
    {
        if (accountRevision is null)
            return new(Array.Empty<SpotifyTrackItem>(), false, null, AccountRevision: null);
        string? version = null;
        ReadGate gate;
        lock (gatesLock)
        {
            if (!gates.TryGetValue(key, out gate!))
                gates[key] = gate = new ReadGate();
            gate.References++;
        }
        var entered = false;
        try
        {
            await gate.Semaphore.WaitAsync(ct);
            entered = true;
            var now = time.GetUtcNow();
            entries.TryGetValue(key, out var entry);
            if (entry is not null && entry.ExpiresAt <= now)
            {
                entries.TryRemove(key, out _);
                entry = null;
            }
            if (maxPages is not null) entry = null;
            if (entry?.NextEligibleAt is { } next && next > now)
            {
                if (!await IsRevisionCurrentAsync(accountRevision, ct)) return Changed(key, accountRevision, entry.Total);
                return new(Array.Empty<SpotifyTrackItem>(), false, entry.SnapshotId, Total: entry.Total, AccountRevision: accountRevision);
            }

            if (readVersion is not null)
            {
                try
                {
                    version = await readVersion(ct);
                    if (!await IsRevisionCurrentAsync(accountRevision, ct)) return Changed(key, accountRevision);
                }
                catch (SpotifyRateLimitException ex)
                {
                    if (!await IsRevisionCurrentAsync(accountRevision, ct)) return Changed(key, accountRevision);
                    StoreDeferred(key, entry?.SnapshotId, entry?.Items ?? [], entry?.Total ?? 0, entry?.NextOffset ?? 0, maxPages, ex.RetryAfter);
                    return new(Array.Empty<SpotifyTrackItem>(), false, entry?.SnapshotId, Total: entry?.Total ?? 0, AccountRevision: accountRevision);
                }
            }

            if (knownSnapshotId is not null && string.Equals(knownSnapshotId, SnapshotFingerprint(accountRevision, version), StringComparison.Ordinal))
                return await IsRevisionCurrentAsync(accountRevision, ct)
                    ? new(Array.Empty<SpotifyTrackItem>(), true, version, IsUnchanged: true, AccountRevision: accountRevision)
                    : Changed(key, accountRevision);

            if (version is not null && entry is { Complete: true } && entry.ExpiresAt > time.GetUtcNow()
                && string.Equals(entry.SnapshotId, version, StringComparison.Ordinal))
                return await IsRevisionCurrentAsync(accountRevision, ct)
                    ? new(entry.Items.ToArray(), true, version, Total: entry.Total, AccountRevision: accountRevision)
                    : Changed(key, accountRevision, entry.Total);

            if (entry is null || !string.Equals(entry.SnapshotId, version, StringComparison.Ordinal))
                entry = new Entry(version, [], 0, 0, false, time.GetUtcNow() + PartialTtl);

            var items = entry.Items.ToList();
            var offset = entry.NextOffset;
            var total = entry.Total;
            var pages = 0;
            IReadOnlyList<SpotifyTrackItem>? firstPage = null;
            try
            {
                // Liked Songs has no snapshot id. Before resuming stored offsets, compare page zero
                // with the accepted prefix. A changed prefix restarts from the current first page.
                if (offset > 0 && version is null)
                {
                    var verifiedPage = await readPage(0, ct);
                    if (!await IsRevisionCurrentAsync(accountRevision, ct)) return Changed(key, accountRevision);
                    firstPage = verifiedPage.Items;
                    if (entry.Total != verifiedPage.Total || !SameIds(items.Take(Math.Min(50, items.Count)), firstPage))
                    {
                        items.Clear();
                        offset = 0;
                        total = 0;
                        entry = new Entry(null, [], 0, 0, false, time.GetUtcNow() + PartialTtl);
                    }
                    else if (entry.Complete && entry.ExpiresAt > time.GetUtcNow())
                    {
                        return new(entry.Items.ToArray(), true, null, Total: entry.Total, AccountRevision: accountRevision);
                    }
                }
                // An accepted final page may still be awaiting the closing version check after a 429.
                while (offset == 0 || offset < total)
                {
                    ct.ThrowIfCancellationRequested();
                    var page = await readPage(offset, ct);
                    if (!await IsRevisionCurrentAsync(accountRevision, ct)) return Changed(key, accountRevision, page.Total);
                    if (page.Items.Count == 0 && !(offset == 0 && page.Total == 0))
                        return new(items.ToArray(), false, version, Total: page.Total, AccountRevision: accountRevision);
                    if (page.NextOffset <= offset)
                        return new(items.ToArray(), false, version, Total: page.Total, AccountRevision: accountRevision);
                    if (offset == 0) firstPage = page.Items.ToArray();
                    items.AddRange(page.Items);
                    total = page.Total;
                    offset = page.NextOffset;
                    pages++;
                    if (offset >= total) break;
                    if (maxPages is { } cap && pages >= cap)
                        return new(items.ToArray(), false, version, Total: total, AccountRevision: accountRevision);
                }
                if (readVersion is not null)
                {
                    var closingVersion = await readVersion(ct);
                    if (!await IsRevisionCurrentAsync(accountRevision, ct)) return Changed(key, accountRevision, total);
                    if (!string.Equals(closingVersion, version, StringComparison.Ordinal))
                    {
                        entries.TryRemove(key, out _);
                        return new(Array.Empty<SpotifyTrackItem>(), false, version, Total: total, AccountRevision: accountRevision);
                    }
                }
                if (version is null && firstPage is not null)
                {
                    var currentFirstPage = await readPage(0, ct);
                    if (!await IsRevisionCurrentAsync(accountRevision, ct)) return Changed(key, accountRevision, total);
                    if (currentFirstPage.Total != total || !SameIds(firstPage, currentFirstPage.Items))
                    {
                        entries.TryRemove(key, out _);
                        return new(Array.Empty<SpotifyTrackItem>(), false, null, Total: total, AccountRevision: accountRevision);
                    }
                }
                var completeTtl = version is null ? VersionlessCompleteTtl : VersionedCompleteTtl;
                var completed = new Entry(version, items, total, offset, true, time.GetUtcNow() + completeTtl);
                if (items.Count <= MaxCachedTracks) entries[key] = completed;
                else entries.TryRemove(key, out _);
                Trim();
                return new(items.ToArray(), true, version, Total: total, AccountRevision: accountRevision);
            }
            catch (SpotifyRateLimitException ex)
            {
                if (!await IsRevisionCurrentAsync(accountRevision, ct)) return Changed(key, accountRevision, total);
                StoreDeferred(key, version, items, total, offset, maxPages, ex.RetryAfter);
                return new(items.ToArray(), false, version, Total: total, AccountRevision: accountRevision);
            }
        }
        catch (SpotifyAccountChangedException)
        {
            return Changed(key, accountRevision);
        }
        finally
        {
            if (entered) gate.Semaphore.Release();
            lock (gatesLock)
            {
                if (--gate.References == 0)
                {
                    gates.Remove(key);
                    gate.Semaphore.Dispose();
                }
            }
        }
    }

    private async Task<bool> IsRevisionCurrentAsync(string expected, CancellationToken ct) =>
        string.Equals(await spotify.GetAccountRevisionAsync(ct), expected, StringComparison.Ordinal);

    private SpotifyCollectionSnapshot Changed(string key, string expected, int total = 0)
    {
        entries.TryRemove(key, out _);
        return new(Array.Empty<SpotifyTrackItem>(), false, null, Total: total, AccountRevision: expected);
    }

    private void Trim()
    {
        foreach (var item in entries.OrderBy(p => p.Value.ExpiresAt).Take(Math.Max(0, entries.Count - MaxEntries)))
            entries.TryRemove(item.Key, out _);
    }

    private void StoreDeferred(string key, string? version, IReadOnlyList<SpotifyTrackItem> items, int total, int nextOffset, int? maxPages, TimeSpan retryAfter)
    {
        var now = time.GetUtcNow();
        var delay = retryAfter > TimeSpan.Zero ? retryAfter : TimeSpan.FromSeconds(5);
        var nextEligibleAt = AddClamped(now, delay);
        // Retain a useful resume window after eligibility, including the default two-hour comparison sweep.
        var expiresAt = AddClamped(nextEligibleAt, PartialTtl);
        var retainedItems = items.Count <= MaxCachedTracks ? items.ToArray() : Array.Empty<SpotifyTrackItem>();
        if (items.Count > MaxCachedTracks) nextOffset = 0;
        if (maxPages is null)
            entries[key] = new Entry(version, retainedItems, total, nextOffset, false, expiresAt) { NextEligibleAt = nextEligibleAt };
        Trim();
    }

    private async Task<(string Key, string? AccountRevision)> KeyAsync(Guid ownerId, string collection, CancellationToken ct)
    {
        var accountRevision = await spotify.GetAccountRevisionAsync(ct);
        var key = ownerId.ToString("N") + ":" + (accountRevision ?? "disconnected") + ":" + collection;
        return (key, accountRevision);
    }

    private static bool SameIds(IEnumerable<SpotifyTrackItem> left, IEnumerable<SpotifyTrackItem> right) =>
        left.Select(x => x.SpotifyId).SequenceEqual(right.Select(x => x.SpotifyId), StringComparer.Ordinal);

    private static DateTimeOffset AddClamped(DateTimeOffset value, TimeSpan delay) =>
        delay > DateTimeOffset.MaxValue - value ? DateTimeOffset.MaxValue : value + delay;

    private sealed class ReadGate
    {
        public SemaphoreSlim Semaphore { get; } = new(1, 1);
        public int References { get; set; }
    }

    private sealed record Entry(string? SnapshotId, IReadOnlyList<SpotifyTrackItem> Items, int Total, int NextOffset, bool Complete, DateTimeOffset ExpiresAt)
    {
        public DateTimeOffset? NextEligibleAt { get; init; }
    }
}

public sealed record SpotifyCollectionReadHealth(int DeferredReads, DateTimeOffset? NextEligibleAt);
