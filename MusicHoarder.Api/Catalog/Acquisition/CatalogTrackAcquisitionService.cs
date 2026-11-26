using System.Collections.Concurrent;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using MusicHoarder.Api.Artists;
using MusicHoarder.Api.Deezer;
using MusicHoarder.Api.Matching;
using MusicHoarder.Api.Options;
using MusicHoarder.Api.Persistence;

namespace MusicHoarder.Api.Catalog.Acquisition;

public sealed record CatalogTrackPosition(int Sequence, string? Position);
public sealed record CatalogTrackAcquireRequest(string ProviderEditionId, IReadOnlyList<CatalogTrackPosition>? Tracks = null);
public sealed record CatalogTrackAcquireOutcome(int Sequence, string? Position, string Title, string Status, string? Reason = null);
public sealed record CatalogTrackAcquireResult(string Status, int Queued, int AlreadyOwned, int AlreadyQueued,
    int Capped, IReadOnlyList<CatalogTrackAcquireOutcome> Tracks);

public sealed class CatalogTrackAcquisitionService(
    MusicHoarderDbContext db,
    IDeezerCatalogService deezer,
    ArtistReleaseQueuer queuer,
    IOptions<MusicEnricherOptions> options)
{
    private static readonly ConcurrentDictionary<Guid, SemaphoreSlim> OwnerLocks = new();

    public async Task<CatalogTrackAcquireResult> AcquireAsync(
        Guid owner,
        int releaseId,
        CatalogTrackAcquireRequest request,
        CancellationToken ct = default)
    {
        var release = await db.CatalogReleases.AsNoTracking()
            .Include(r => r.Tracks)
            .FirstOrDefaultAsync(r => r.Id == releaseId, ct);
        if (release is null)
            return new("not-found", 0, 0, 0, 0, []);

        var edition = await deezer.GetAlbumAsync(request.ProviderEditionId, ct);
        var audioTracks = release.Tracks
            .Where(t => string.IsNullOrWhiteSpace(t.Type) || t.Type.Equals("track", StringComparison.OrdinalIgnoreCase))
            .OrderBy(t => t.Sequence)
            .ToList();

        var requested = request.Tracks is { Count: > 0 }
            ? request.Tracks
            : audioTracks.Select(t => new CatalogTrackPosition(t.Sequence, t.Position)).ToList();

        if (edition is null || edition.Tracks.Count == 0)
        {
            var missing = requested.Select(r => OutcomeForMissing(release, r, "unresolved", "Provider edition not found."))
                .ToList();
            return new(missing.Any(o => o.Status == "unresolved") ? "unavailable" : "unavailable", 0, 0, 0, 0, missing);
        }

        var ownerLock = OwnerLocks.GetOrAdd(owner, static _ => new SemaphoreSlim(1, 1));
        await ownerLock.WaitAsync(ct);
        try
        {
            try
            {
                var explicitSelection = request.Tracks is { Count: > 0 };
                return await AcquireLockedAsync(owner, release, edition, audioTracks, requested, explicitSelection, ct);
            }
            catch (DbUpdateException ex) when (IsUniqueDeezerConflict(ex))
            {
                db.ChangeTracker.Clear();
                var explicitSelection = request.Tracks is { Count: > 0 };
                return await AcquireLockedAsync(owner, release, edition, audioTracks, requested, explicitSelection, ct);
            }
        }
        finally
        {
            ownerLock.Release();
        }
    }

    private async Task<CatalogTrackAcquireResult> AcquireLockedAsync(
        Guid owner,
        CatalogRelease release,
        DeezerAlbumDetail edition,
        IReadOnlyList<CatalogTrack> audioTracks,
        IReadOnlyList<CatalogTrackPosition> requested,
        bool explicitSelection,
        CancellationToken ct)
    {
        var budget = Math.Max(0, options.Value.ArtistRequestMaxTracks);
        var artist = release.ArtistDisplay ?? "Unknown";

        var ownedTitles = await db.Songs.IgnoreQueryFilters().AsNoTracking()
            .Where(s => s.OwnerUserId == owner && s.DeletedAtUtc == null && s.DiscogsReleaseId == release.DiscogsId)
            .Select(s => s.Title)
            .ToListAsync(ct);
        var ownedKeys = ownedTitles
            .Select(TitleNormalizer.NormalizeForSearch)
            .Where(k => k.Length > 0)
            .ToHashSet(StringComparer.Ordinal);

        var albumKey = TitleNormalizer.NormalizeForSearch(edition.Title);
        var artistSongRows = await ArtistSongs.LoadAsync(
            db.Songs.IgnoreQueryFilters().Where(s => s.OwnerUserId == owner), artist, ct);
        var albumOwned = artistSongRows
            .Where(s => TitleNormalizer.NormalizeForSearch(s.Album) == albumKey)
            .Select(s => new OwnedTrackInfo(s.Id, s.MusicBrainzId, s.DiscNumber, s.TrackNumber, s.Title))
            .ToList();
        var claims = await LoadClaimsAsync(owner, ct);

        var outcomes = new List<CatalogTrackAcquireOutcome>();
        var deezerIdsToQueue = new HashSet<string>(StringComparer.Ordinal);
        var pendingQueue = new Dictionary<int, string>();

        foreach (var req in requested)
        {
            var catalog = audioTracks.FirstOrDefault(t => t.Sequence == req.Sequence);
            if (catalog is null || !CatalogPositionMatches(req, catalog))
            {
                outcomes.Add(new(req.Sequence, req.Position, catalog?.Title ?? $"#{req.Sequence}", "unresolved",
                    catalog is null ? "No catalog track at this sequence." : "Position does not match this release."));
                continue;
            }

            var providerTrack = FindProviderTrack(edition.Tracks, catalog);
            if (providerTrack is null)
            {
                outcomes.Add(new(catalog.Sequence, req.Position ?? catalog.Position, catalog.Title, "unresolved",
                    "No matching track on the provider edition."));
                continue;
            }

            var titleKey = TitleNormalizer.NormalizeForSearch(catalog.Title);
            if ((titleKey.Length > 0 && ownedKeys.Contains(titleKey))
                || IsOwnedOnAlbum(catalog, albumOwned))
            {
                outcomes.Add(new(catalog.Sequence, req.Position ?? catalog.Position, catalog.Title, "already-owned", null));
                continue;
            }

            var deezerId = providerTrack.Id;
            if (deezerId is not null && claims.DeezerIds.Contains(deezerId))
            {
                outcomes.Add(new(catalog.Sequence, req.Position ?? catalog.Position, catalog.Title, "already-queued", null));
                continue;
            }

            if (!explicitSelection
                && ClaimKey(artist, catalog.Title) is { } key
                && claims.Tracks.Contains(key))
            {
                outcomes.Add(new(catalog.Sequence, req.Position ?? catalog.Position, catalog.Title, "already-queued", null));
                continue;
            }

            if (pendingQueue.Count >= budget)
            {
                outcomes.Add(new(catalog.Sequence, req.Position ?? catalog.Position, catalog.Title, "capped", null));
                continue;
            }

            if (deezerId is null)
            {
                outcomes.Add(new(catalog.Sequence, req.Position ?? catalog.Position, catalog.Title, "unresolved",
                    "Provider track has no id."));
                continue;
            }

            deezerIdsToQueue.Add(deezerId);
            pendingQueue[catalog.Sequence] = deezerId;
            outcomes.Add(new(catalog.Sequence, req.Position ?? catalog.Position, catalog.Title, "queued", null));
        }

        if (deezerIdsToQueue.Count > 0)
        {
            var claimsBefore = new HashSet<string>(claims.DeezerIds, StringComparer.Ordinal);
            await queuer.QueueTracklistAsync(
                owner, artist, edition, EnrichmentProvider.Deezer, ArtistReleaseKinds.Album,
                CatalogAcquisitionService.QueueOrigin, budget, false, ct, deezerIdsToQueue);
            var claimsAfter = await LoadClaimsAsync(owner, ct);
            foreach (var (sequence, deezerId) in pendingQueue)
            {
                var idx = outcomes.FindIndex(o => o.Sequence == sequence && o.Status == "queued");
                if (idx < 0) continue;
                var row = outcomes[idx];
                string outcomeStatus;
                if (claimsAfter.DeezerIds.Contains(deezerId))
                    outcomeStatus = claimsBefore.Contains(deezerId) ? "already-queued" : "queued";
                else
                {
                    var catalog = audioTracks.First(t => t.Sequence == sequence);
                    outcomeStatus = IsOwnedOnAlbum(catalog, albumOwned)
                        || (TitleNormalizer.NormalizeForSearch(catalog.Title) is { Length: > 0 } tk && ownedKeys.Contains(tk))
                        ? "already-owned"
                        : "unresolved";
                }

                outcomes[idx] = row with { Status = outcomeStatus };
            }
        }

        var queued = outcomes.Count(o => o.Status == "queued");
        var alreadyOwned = outcomes.Count(o => o.Status == "already-owned");
        var alreadyQueued = outcomes.Count(o => o.Status == "already-queued");
        var capped = outcomes.Count(o => o.Status == "capped");
        var status = queued > 0 ? "queued" : alreadyOwned > 0 || alreadyQueued > 0 ? "partial" : "unavailable";
        return new(status, queued, alreadyOwned, alreadyQueued, capped, outcomes);
    }

    private static DeezerAlbumTrackItem? FindProviderTrack(
        IReadOnlyList<DeezerAlbumTrackItem> editionTracks,
        CatalogTrack catalog)
    {
        var disc = catalog.DiscNumber ?? 1;
        if (catalog.TrackNumber is int trackNum)
            return editionTracks.FirstOrDefault(t => t.DiscNumber == disc && t.TrackNumber == trackNum);

        var titleKey = TitleNormalizer.NormalizeForSearch(catalog.Title);
        if (titleKey.Length == 0) return null;

        var onCatalogDisc = editionTracks
            .Where(t => t.DiscNumber == disc && TitleNormalizer.NormalizeForSearch(t.Title) == titleKey)
            .OrderBy(t => t.TrackNumber)
            .FirstOrDefault();
        if (onCatalogDisc is not null) return onCatalogDisc;

        return editionTracks
            .Where(t => TitleNormalizer.NormalizeForSearch(t.Title) == titleKey)
            .OrderBy(t => t.DiscNumber)
            .ThenBy(t => t.TrackNumber)
            .FirstOrDefault();
    }

    private static CatalogTrackAcquireOutcome OutcomeForMissing(
        CatalogRelease release, CatalogTrackPosition req, string status, string reason)
    {
        var catalog = release.Tracks.FirstOrDefault(t => t.Sequence == req.Sequence);
        return new(req.Sequence, req.Position, catalog?.Title ?? $"#{req.Sequence}", status, reason);
    }

    private static bool IsOwnedOnAlbum(CatalogTrack catalog, IReadOnlyList<OwnedTrackInfo> albumOwned)
    {
        foreach (var s in albumOwned)
        {
            if (s.TrackNumber is not null
                && (s.DiscNumber ?? 1) == (catalog.DiscNumber ?? 1)
                && s.TrackNumber == catalog.TrackNumber)
                return true;
        }

        var titleKey = TitleNormalizer.NormalizeForSearch(catalog.Title);
        if (titleKey.Length == 0) return false;
        return albumOwned.Any(s => TitleNormalizer.NormalizeForSearch(s.Title) == titleKey);
    }

    private static bool CatalogPositionMatches(CatalogTrackPosition req, CatalogTrack catalog)
    {
        if (string.IsNullOrWhiteSpace(req.Position))
            return true;
        return string.Equals(req.Position, catalog.Position, StringComparison.OrdinalIgnoreCase)
            || string.Equals(req.Position, catalog.Sequence.ToString(), StringComparison.OrdinalIgnoreCase)
            || (catalog.DiscNumber is int disc && catalog.TrackNumber is int num
                && string.Equals(req.Position, $"{disc}-{num:00}", StringComparison.OrdinalIgnoreCase));
    }

    private sealed record TrackClaims(HashSet<(string, string)> Tracks, HashSet<string> DeezerIds);

    private async Task<TrackClaims> LoadClaimsAsync(Guid ownerId, CancellationToken ct)
    {
        var rows = await db.WishlistItems
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Where(w => w.OwnerUserId == ownerId)
            .Select(w => new { w.Artist, w.Title, w.Status, w.NextAttemptAtUtc, w.DeezerTrackId })
            .ToListAsync(ct);

        var claims = new TrackClaims(new(), new(StringComparer.Ordinal));
        foreach (var row in rows)
        {
            if (row.DeezerTrackId is not null) claims.DeezerIds.Add(row.DeezerTrackId);

            var inFlight = row.Status != WishlistItemStatus.NotFound
                && (row.Status != WishlistItemStatus.Failed || row.NextAttemptAtUtc != null);
            if (inFlight && ClaimKey(row.Artist, row.Title) is { } key) claims.Tracks.Add(key);
        }

        return claims;
    }

    private static (string, string)? ClaimKey(string? artist, string? title)
    {
        var a = TitleNormalizer.NormalizeForSearch(artist);
        var t = TitleNormalizer.NormalizeForSearch(title);
        return a.Length == 0 || t.Length == 0 ? null : (a, t);
    }

    private static bool IsUniqueDeezerConflict(DbUpdateException ex)
    {
        var message = ex.InnerException?.Message ?? ex.Message;
        return message.Contains("DeezerTrackId", StringComparison.OrdinalIgnoreCase)
            || message.Contains("IX_WishlistItems_OwnerUserId_DeezerTrackId", StringComparison.OrdinalIgnoreCase)
            || message.Contains("unique", StringComparison.OrdinalIgnoreCase);
    }
}