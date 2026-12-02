using Microsoft.EntityFrameworkCore;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using MusicHoarder.Api.Discogs;
using MusicHoarder.Api.Enrichment;
using MusicHoarder.Api.Options;
using MusicHoarder.Api.Persistence;

namespace MusicHoarder.Api.Catalog.Ingestion;

/// <summary>
/// Refreshes catalog documents and resumes interrupted listings from persisted pages.
/// </summary>
public sealed class CatalogFetcher(
    IDiscogsClient client,
    ICatalogIngestor ingestor,
    MusicHoarderDbContext db,
    TimeProvider time,
    IOptionsMonitor<DiscogsOptions> options,
    ILogger<CatalogFetcher> logger) : ICatalogFetcher
{
    public const int ListingPageSize = 100;
    private static readonly SemaphoreSlim[] ListingLocks = Enumerable.Range(0, 64).Select(_ => new SemaphoreSlim(1)).ToArray();

    public async Task<CatalogArtist?> EnsureArtistAsync(long discogsId, bool withDiscography, bool force = false, CancellationToken ct = default)
    {
        var existing = await db.CatalogArtists.FirstOrDefaultAsync(a => a.DiscogsId == discogsId, ct);
        if (!force && IsFresh(existing) && (!withDiscography || existing!.DiscographyFetchedAtUtc.HasValue
            && !await db.CatalogListingPages.AnyAsync(p => p.Kind == "Artist" && p.DiscogsId == discogsId, ct)))
            return existing;

        if (!client.IsEnabled || !options.CurrentValue.Enabled)
            return existing;

        DiscogsDocument<DiscogsArtist>? document;
        try
        {
            document = await client.GetArtistAsync(discogsId, ct);
        }
        catch (DiscogsApiException ex) when (ex.StatusCode == 404)
        {
            await ingestor.MarkUnavailableAsync(CatalogEntityKind.Artist, discogsId, null, ct);
            return null;
        }

        if (document is null)
        {
            await ingestor.MarkUnavailableAsync(CatalogEntityKind.Artist, discogsId, null, ct);
            return null;
        }

        var artist = await ingestor.UpsertArtistAsync(document, ct);

        if (withDiscography)
        {
            await PageAllAsync(
                discogsId, "Artist", (page, token) => client.GetArtistReleasesAsync(discogsId, page, ListingPageSize, token),
                (items, complete) => ingestor.UpsertArtistDiscographyAsync(artist.Id, items, complete, ct), ct);
        }

        return artist;
    }

    public async Task<CatalogLabel?> EnsureLabelAsync(long discogsId, bool withReleases, bool force = false, CancellationToken ct = default)
    {
        var existing = await db.CatalogLabels.FirstOrDefaultAsync(l => l.DiscogsId == discogsId, ct);
        if (!force && IsFresh(existing) && (!withReleases || existing!.ReleasesFetchedAtUtc.HasValue
            && !await db.CatalogListingPages.AnyAsync(p => p.Kind == "Label" && p.DiscogsId == discogsId, ct)))
            return existing;

        if (!client.IsEnabled || !options.CurrentValue.Enabled)
            return existing;

        DiscogsDocument<DiscogsLabel>? document;
        try
        {
            document = await client.GetLabelAsync(discogsId, ct);
        }
        catch (DiscogsApiException ex) when (ex.StatusCode == 404)
        {
            await ingestor.MarkUnavailableAsync(CatalogEntityKind.Label, discogsId, null, ct);
            return null;
        }

        if (document is null)
        {
            await ingestor.MarkUnavailableAsync(CatalogEntityKind.Label, discogsId, null, ct);
            return null;
        }

        var label = await ingestor.UpsertLabelAsync(document, ct);

        if (withReleases)
        {
            await PageAllAsync(
                discogsId, "Label", (page, token) => client.GetLabelReleasesAsync(discogsId, page, ListingPageSize, token),
                (items, complete) => ingestor.UpsertLabelReleasesAsync(label.Id, items, complete, ct), ct);
        }

        return label;
    }

    public async Task<CatalogMaster?> EnsureMasterAsync(long discogsId, bool withVersions, bool force = false, CancellationToken ct = default)
    {
        var existing = await db.CatalogMasters.FirstOrDefaultAsync(m => m.DiscogsId == discogsId, ct);
        if (!force && IsFresh(existing) && (!withVersions || existing!.VersionsFetchedAtUtc.HasValue
            && !await db.CatalogListingPages.AnyAsync(p => p.Kind == "Master" && p.DiscogsId == discogsId, ct)))
            return existing;

        if (!client.IsEnabled || !options.CurrentValue.Enabled)
            return existing;

        DiscogsDocument<DiscogsMaster>? document;
        try
        {
            document = await client.GetMasterAsync(discogsId, ct);
        }
        catch (DiscogsApiException ex) when (ex.StatusCode == 404)
        {
            await ingestor.MarkUnavailableAsync(CatalogEntityKind.Master, discogsId, null, ct);
            return null;
        }

        if (document is null)
        {
            await ingestor.MarkUnavailableAsync(CatalogEntityKind.Master, discogsId, null, ct);
            return null;
        }

        var master = await ingestor.UpsertMasterAsync(document, ct);

        if (withVersions)
        {
            await PageAllAsync(
                discogsId, "Master",
                (page, token) => client.GetMasterVersionsAsync(discogsId, page, ListingPageSize, ct: token),
                (items, complete) => ingestor.UpsertMasterVersionsAsync(master.Id, items, complete, ct), ct);
        }

        return master;
    }

    public Task<CatalogRelease?> EnsureReleaseAsync(long discogsId, bool force = false, CancellationToken ct = default) =>
        EnsureReleaseAsync(discogsId, force, ct, ct);

    public Task<CatalogRelease?> RefreshReleaseDetailAsync(long discogsId, CancellationToken budget, CancellationToken caller) =>
        EnsureReleaseAsync(discogsId, false, budget, caller);

    private async Task<CatalogRelease?> EnsureReleaseAsync(long discogsId, bool force, CancellationToken ct, CancellationToken caller)
    {
        var existing = await db.CatalogReleases.FirstOrDefaultAsync(r => r.DiscogsId == discogsId, caller);
        if (!force && IsFresh(existing))
            return existing;

        if (!client.IsEnabled || !options.CurrentValue.Enabled)
            return existing;

        DiscogsDocument<DiscogsRelease>? document;
        try
        {
            document = await client.GetReleaseAsync(discogsId, ct);
        }
        catch (DiscogsApiException ex) when (ex.StatusCode == 404)
        {
            await ingestor.MarkUnavailableAsync(CatalogEntityKind.Release, discogsId, null, ct);
            return null;
        }
        catch (Exception ex) when (!caller.IsCancellationRequested &&
            ex is DiscogsApiException or ProviderRateLimitedException or HttpRequestException or OperationCanceledException)
        {
            // The detail endpoint can serve the saved graph. Other callers still need the
            // provider exception (in particular Retry-After) to schedule their next attempt.
            await ingestor.MarkUnavailableAsync(CatalogEntityKind.Release, discogsId, "Release refresh failed", caller);
            throw;
        }

        if (document is null)
        {
            await ingestor.MarkUnavailableAsync(CatalogEntityKind.Release, discogsId, null, ct);
            return null;
        }

        var release = await ingestor.UpsertReleaseAsync(document, ct);

        if (release.MasterDiscogsId is long masterId and > 0)
            await EnsureMasterAsync(masterId, withVersions: false, force: false, ct);

        return release;
    }

    private bool IsFresh(CatalogResource? row)
    {
        if (row is null) return false;
        if (row.FetchState != CatalogFetchState.Fetched) return false;
        if (row.RefreshAfterUtc is not DateTime refresh) return false;
        return refresh > time.GetUtcNow().UtcDateTime;
    }

    private async Task PageAllAsync<T>(
        long discogsId, string kind, Func<int, CancellationToken, Task<DiscogsPage<T>?>> fetchPage,
        Func<List<T>, bool, Task<int>> apply, CancellationToken ct)
    {
        var gate = ListingLocks[(uint)HashCode.Combine(kind, discogsId) % ListingLocks.Length];
        await gate.WaitAsync(ct);
        try
        {
            var saved = await db.CatalogListingPages.Where(p => p.Kind == kind && p.DiscogsId == discogsId)
                .OrderBy(p => p.Page).ToListAsync(ct);
            if (saved.Count > 0 && saved[0].FetchedAtUtc < time.GetUtcNow().UtcDateTime.AddDays(-1))
            {
                db.RemoveRange(saved);
                await db.SaveChangesAsync(ct);
                saved.Clear();
            }

            var all = new List<T>();
            for (var page = 1; ; page++)
            {
                DiscogsPage<T>? result;
                if (page <= saved.Count)
                    result = JsonSerializer.Deserialize<DiscogsPage<T>>(saved[page - 1].Payload, DiscogsJson.Options);
                else
                {
                    result = await fetchPage(page, ct);
                    if (result != null && page < result.Pagination.Pages)
                    {
                        var checkpoint = new CatalogListingPage { Kind = kind, DiscogsId = discogsId, Page = page,
                            FetchedAtUtc = time.GetUtcNow().UtcDateTime, Payload = JsonSerializer.Serialize(result, DiscogsJson.Options) };
                        db.Add(checkpoint);
                        await db.SaveChangesAsync(ct);
                        saved.Add(checkpoint);
                    }
                }
                if (result == null)
                {
                    logger.LogWarning("Incomplete {Kind} {DiscogsId} listing at page {Page}", kind, discogsId, page);
                    await apply(all, false);
                    return;
                }
                all.AddRange(result.Items);
                if (page < result.Pagination.Pages) continue;
                await apply(all, true);
                db.RemoveRange(saved);
                await db.SaveChangesAsync(ct);
                return;
            }
        }
        finally
        {
            gate.Release();
        }
    }
}
