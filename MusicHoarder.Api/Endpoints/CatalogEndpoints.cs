using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using MusicHoarder.Api.Auth;
using MusicHoarder.Api.Auth.EndpointFilters;
using MusicHoarder.Api.Catalog;
using MusicHoarder.Api.Catalog.Joint;
using MusicHoarder.Api.Catalog.Query;
using MusicHoarder.Api.Spotify;
using MusicHoarder.Api.Options;
using MusicHoarder.Api.Jobs;
using MusicHoarder.Api.Artists;
using MusicHoarder.Api.Catalog.Acquisition;
using MusicHoarder.Api.Deezer;
using MusicHoarder.Api.Discogs;
using MusicHoarder.Api.Persistence;
using MusicHoarder.Api.Enrichment;

namespace MusicHoarder.Api.Endpoints;

/// <summary>
/// Admin browse + acquire surface for the Discogs catalog graph under <c>/api/catalog</c>.
/// DI and mapping into the app are wired by the parent (do not edit ServiceCollectionExtensions).
/// </summary>
public static class CatalogEndpoints
{
    public static IEndpointRouteBuilder MapCatalogEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/catalog").RequireAdmin().WithTags("Catalog");

        group.MapGet("/artists", ListArtists);
        group.MapGet("/artists/{id:int}", GetArtist);
        group.MapGet("/labels", ListLabels);
        group.MapGet("/labels/{id:int}", GetLabel);
        group.MapGet("/discogs/artists/{id:long:min(1)}/releases", ListDiscogsArtistReleases);
        group.MapGet("/discogs/labels/{id:long:min(1)}/releases", ListDiscogsLabelReleases);
        group.MapPost("/discogs/releases/{id:long:min(1)}/resolve", ResolveDiscogsRelease);
        group.MapPost("/discogs/masters/{id:long:min(1)}/resolve", ResolveDiscogsMaster);
        group.MapPost("/discogs/artists/{id:long:min(1)}/resolve", ResolveDiscogsArtist);
        group.MapPost("/discogs/labels/{id:long:min(1)}/resolve", ResolveDiscogsLabel);
        group.MapPost("/discogs/releases/queue", QueueDiscogsReleases);
        group.MapPost("/joint/spotify/queue", QueueSpotifyAlbum);
        group.MapGet("/masters", ListMasters);
        group.MapGet("/masters/{id:int}", GetMaster);
        group.MapGet("/releases", ListReleases);
        group.MapGet("/releases/{id:int}", GetRelease);
        group.MapPut("/releases/{id:int}/personal-tags", AddPersonalTag);
        group.MapGet("/tracks", ListTracks);
        group.MapGet("/styles", ListStyles);
        group.MapGet("/facets", GetFacets);
        group.MapGet("/library-artist", FindLibraryArtist);
        group.MapGet("/library-profile", LibraryProfiles.GetResolvedAsync);
        group.MapGet("/releases/{id:int}/availability", GetAvailability);
        group.MapPost("/releases/{id:int}/acquire", Acquire);
        group.MapGet("/images/{id:int}", GetImage);

        // Joint provider sections are read-only discovery data used by Listen. Keep this one
        // authenticated read outside the admin catalog group; every acquire/queue route remains admin-only.
        app.MapGet("/api/catalog/joint/artist", GetJointArtistSection)
            .WithTags("Catalog");

        return app;
    }

    internal static async Task<IResult> AddPersonalTag(int id, [FromBody] string term,
        ICurrentUserAccessor viewer, MusicHoarderDbContext db, CancellationToken ct)
    {
        if (viewer.UserId == Guid.Empty) return Results.Unauthorized();
        if (string.IsNullOrWhiteSpace(term) || term.Trim().Length > 128) return Results.BadRequest();
        if (!await db.CatalogReleases.AnyAsync(r => r.Id == id, ct)) return Results.NotFound();
        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO "EditionPersonalTags" ("UserId", "ReleaseId", "Term")
            VALUES ({viewer.UserId}, {id}, {term.Trim()}) ON CONFLICT DO NOTHING
            """, ct);
        return Results.NoContent();
    }

    private static readonly TimeSpan DetailTimeout = TimeSpan.FromSeconds(90);

    private static async Task RefreshDetailAsync(Func<CancellationToken, Task> refresh, CancellationToken ct, TimeSpan? timeout = null)
    {
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(ct);
        budget.CancelAfter(timeout ?? DetailTimeout);
        try
        {
            await refresh(budget.Token);
        }
        catch (Exception ex) when (ex is DiscogsApiException or ProviderRateLimitedException or HttpRequestException)
        {
            // The stored graph remains browsable during a provider outage or rate limit.
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            // Provider timeout. Caller cancellation still propagates.
        }
    }

    internal static async Task<IResult> ListArtists(
        [AsParameters] CatalogListQuery query, ICatalogQueryService catalog, CancellationToken ct) =>
        Results.Ok(await catalog.ListArtistsAsync(query, ct));

    internal static async Task<IResult> GetArtist(int id, ICatalogQueryService catalog, ICatalogFetcher fetcher, CancellationToken ct)
    {
        var dto = await catalog.GetArtistAsync(id, ct);
        if (dto is null) return Results.NotFound();
        await RefreshDetailAsync(token => fetcher.EnsureArtistAsync(dto.DiscogsId, withDiscography: true, ct: token), ct);
        return Results.Ok(await catalog.GetArtistAsync(id, ct));
    }

    internal static async Task<IResult> ListLabels(
        [AsParameters] CatalogListQuery query, ICatalogQueryService catalog, CancellationToken ct) =>
        Results.Ok(await catalog.ListLabelsAsync(query, ct));

    internal static async Task<IResult> GetLabel(int id, ICatalogQueryService catalog, ICatalogFetcher fetcher, CancellationToken ct)
    {
        var dto = await catalog.GetLabelAsync(id, ct);
        if (dto is null) return Results.NotFound();
        await RefreshDetailAsync(token => fetcher.EnsureLabelAsync(dto.DiscogsId, withReleases: true, ct: token), ct);
        return Results.Ok(await catalog.GetLabelAsync(id, ct));
    }

    internal static async Task<IResult> ListDiscogsArtistReleases(long id, int page, IDiscogsClient client, MusicHoarderDbContext db, CancellationToken ct)
    {
        if (page < 1) return Results.BadRequest();
        DiscogsPage<DiscogsArtistReleaseEntry>? result;
        try
        {
            result = await client.GetArtistReleasesAsync(id, page, 100, ct);
        }
        catch (Exception ex) when (ex is DiscogsApiException or ProviderRateLimitedException)
        {
            return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
        }
        if (result == null) return Results.NotFound();
        var releaseIds = result.Items.Select(e => e.Type == "master" ? e.MainRelease : e.Id).OfType<long>().ToArray();
        var masterIds = result.Items.Where(e => e.Type == "master").Select(e => e.Id).ToArray();
        var local = await db.CatalogReleases.Where(r => releaseIds.Contains(r.DiscogsId))
            .ToDictionaryAsync(r => r.DiscogsId, r => (int?)r.Id, ct);
        var masters = await db.CatalogMasters.Where(m => masterIds.Contains(m.DiscogsId))
            .ToDictionaryAsync(m => m.DiscogsId, m => (int?)m.Id, ct);
        var owned = await db.Songs.Where(s => s.DeletedAtUtc == null &&
            (releaseIds.Contains(s.DiscogsReleaseId ?? 0) || masterIds.Contains(s.DiscogsMasterId ?? 0)))
            .Select(s => new { s.DiscogsReleaseId, s.DiscogsMasterId }).Distinct().ToListAsync(ct);
        var editionsOwned = owned.Select(s => s.DiscogsReleaseId).ToHashSet();
        var mastersOwned = owned.Select(s => s.DiscogsMasterId).ToHashSet();
        var items = result.Items.Select(e =>
        {
            var master = e.Type == "master";
            var edition = master ? e.MainRelease : e.Id;
            return new CatalogDiscographyItemDto(master ? "master" : "release", master ? masters.GetValueOrDefault(e.Id) : null,
                local.GetValueOrDefault(edition ?? 0), e.Id, e.Title ?? "Untitled", e.Artist, e.Year, e.Role, e.Format,
                e.Label, null, e.Thumb, (edition.HasValue && editionsOwned.Contains(edition)) || (master && mastersOwned.Contains(e.Id)), edition);
        }).ToArray();
        return Results.Ok(new DiscogsPage<CatalogDiscographyItemDto>(result.Pagination, items));
    }

    internal static async Task<IResult> ListDiscogsLabelReleases(long id, int page, IDiscogsClient client, MusicHoarderDbContext db, CancellationToken ct)
    {
        if (page < 1) return Results.BadRequest();
        DiscogsPage<DiscogsLabelReleaseEntry>? result;
        try
        {
            result = await client.GetLabelReleasesAsync(id, page, 100, ct);
        }
        catch (Exception ex) when (ex is DiscogsApiException or ProviderRateLimitedException)
        {
            return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
        }
        if (result == null) return Results.NotFound();
        var ids = result.Items.Select(e => e.Id).Distinct().ToArray();
        var local = await db.CatalogReleases.Where(r => ids.Contains(r.DiscogsId))
            .ToDictionaryAsync(r => r.DiscogsId, r => (int?)r.Id, ct);
        var owned = (await db.Songs.Where(s => s.DeletedAtUtc == null && s.DiscogsReleaseId.HasValue
                && ids.Contains(s.DiscogsReleaseId.Value)).Select(s => s.DiscogsReleaseId!.Value).Distinct().ToListAsync(ct)).ToHashSet();
        var items = result.Items.Select(e => new CatalogDiscographyItemDto("release", null,
            local.GetValueOrDefault(e.Id), e.Id, e.Title ?? "Untitled", e.Artist, e.Year, null,
            e.Format, null, e.Catno, e.Thumb, owned.Contains(e.Id)));
        return Results.Ok(new DiscogsPage<CatalogDiscographyItemDto>(result.Pagination, items.ToArray()));
    }

    internal static async Task<IResult> ResolveDiscogsRelease(long id, ICatalogFetcher fetcher, CancellationToken ct)
    {
        var release = await fetcher.EnsureReleaseAsync(id, ct: ct);
        return release == null ? Results.NotFound() : Results.Ok(new { release.Id });
    }

    internal static async Task<IResult> ResolveDiscogsMaster(long id, ICatalogFetcher fetcher, CancellationToken ct)
    {
        var master = await fetcher.EnsureMasterAsync(id, withVersions: false, ct: ct);
        return master == null ? Results.NotFound() : Results.Ok(new { master.Id });
    }

    internal static async Task<IResult> ResolveDiscogsArtist(long id, ICatalogFetcher fetcher, CancellationToken ct)
    {
        var artist = await fetcher.EnsureArtistAsync(id, withDiscography: false, ct: ct);
        return artist == null ? Results.NotFound() : Results.Ok(new { artist.Id });
    }

    internal static async Task<IResult> ResolveDiscogsLabel(long id, ICatalogFetcher fetcher, CancellationToken ct)
    {
        var label = await fetcher.EnsureLabelAsync(id, withReleases: false, ct: ct);
        return label == null ? Results.NotFound() : Results.Ok(new { label.Id });
    }

    internal static async Task<IResult> QueueDiscogsReleases(long[] releaseIds, ICatalogFetcher fetcher,
        ICatalogAcquisitionService acquisition, ArtistReleaseQueuer queuer, MusicHoarderDbContext db, ICurrentUserAccessor user, JobManager jobs,
        IOptions<MusicEnricherOptions> options, CancellationToken ct)
    {
        if (!options.Value.EnableWishlistDownloads)
            return Results.Conflict(new { message = "Downloads are off on this server." });
        if (releaseIds.Length == 0 || releaseIds.Any(id => id < 1)) return Results.BadRequest();

        var ids = releaseIds.Distinct().ToArray();
        var budget = Math.Max(1, options.Value.ArtistRequestMaxTracks);
        var elapsed = System.Diagnostics.Stopwatch.StartNew();
        var queued = 0;
        var started = false;
        var results = new List<ArtistDiscographyEndpoints.AcquireReleaseResult>();
        foreach (var id in ids.Take(200))
        {
            // Leave time to finish the current provider lookup and return its committed counts.
            if (queued >= budget || elapsed.Elapsed >= TimeSpan.FromSeconds(90)) break;
            var release = await fetcher.EnsureReleaseAsync(id, ct: ct);
            var result = release == null ? null :
                await acquisition.AcquireAsync(user.UserId, release.Id, null, ct, budget - queued);
            if (release != null && result?.Status == "unavailable")
            {
                var edition = await db.CatalogReleases.AsNoTracking().Include(r => r.Tracks)
                    .Include(r => r.Credits).Include(r => r.Formats).SingleAsync(r => r.Id == release.Id, ct);
                var tracks = edition.Tracks.Where(t => t.Type == "track" && !string.IsNullOrWhiteSpace(t.Title))
                    .OrderBy(t => t.Sequence).Select((t, i) => new DeezerAlbumTrackItem(
                        t.DiscNumber ?? 1, t.TrackNumber ?? i + 1, t.Title, (t.DurationSeconds ?? 0) * 1000, null,
                        edition.Credits.Where(c => c.TrackSequence == t.Sequence && c.Kind == CatalogCreditKind.Main)
                            .OrderBy(c => c.Sequence).Select(c => c.Name).FirstOrDefault())).ToList();
                if (tracks.Count > 0 && !string.IsNullOrWhiteSpace(edition.ArtistDisplay))
                {
                    var detail = new DeezerAlbumDetail(id.ToString(), edition.Title, edition.ArtistDisplay,
                        edition.Year, edition.Thumb, tracks);
                    var fallback = await queuer.QueueTracklistAsync(user.UserId, edition.ArtistDisplay, detail,
                        EnrichmentProvider.Discogs, CatalogAcquisitionService.KindFromRelease(edition),
                        WishlistItemOrigin.ArtistRequest, budget - queued, true, ct);
                    result = new("queued", fallback.Queued + fallback.Requeued, null, fallback.Error, [],
                        fallback.AlreadyOwned, fallback.AlreadyQueued, fallback.Capped);
                }
            }
            var count = result?.Queued ?? 0;
            queued += count;
            // Start after the wishlist commit, including when a later edition fails or the caller leaves.
            if (count > 0) started |= jobs.TryStartJob(JobType.Download, out _, out _);
            results.Add(new(id.ToString(), release?.Title, count, 0, result?.AlreadyOwned ?? 0,
                result?.AlreadyQueued ?? 0, result?.Capped ?? 0, result?.Status == "already-owned"
                    ? null : result?.Message ?? (result == null ? "Release not found." : null)));
        }
        return Results.Ok(new { queued, capped = results.Sum(r => r.Capped),
            skippedReleases = ids.Length - results.Count, jobStarted = started, results });
    }

    /// <summary>
    /// One provider's section of the joint artist page. Each source is its own request, so a provider that
    /// is down is one failed section and never takes the others with it.
    /// </summary>
    internal static async Task<IResult> GetJointArtistSection(
        [FromQuery] string? source, [FromQuery] string? name, [FromQuery] int? artistId,
        CatalogJointArtistService joint, ICurrentUserAccessor viewer, CancellationToken ct)
    {
        if (viewer.User is null) return Results.Unauthorized();
        if (!JointSources.IsKnown(source) || string.IsNullOrWhiteSpace(name))
            return Results.BadRequest(new { message = "source (spotify|deezer) and name are required" });
        if (artistId is <= 0)
            return Results.BadRequest(new { message = "artistId must be positive" });
        return Results.Ok(await joint.BuildAsync(source!, name.Trim(), ct, artistId));
    }

    public sealed record QueueSpotifyAlbumRequest(string Artist, IReadOnlyList<string> AlbumIds, string? Kind);

    /// <summary>"Get" for a Spotify album listed on the joint page: its tracklist is queued like any release.</summary>
    internal static async Task<IResult> QueueSpotifyAlbum(
        QueueSpotifyAlbumRequest body, ISpotifyCatalogSearchService spotify, ISpotifyAppCredentialsProvider credentials,
        ArtistReleaseQueuer queuer, ICurrentUserAccessor user, JobManager jobs,
        IOptions<MusicEnricherOptions> options, CancellationToken ct)
    {
        if (!options.Value.EnableWishlistDownloads)
            return Results.Conflict(new { message = "Downloads are off on this server." });
        if (!options.Value.EnableSpotifyApiProvider)
            return Results.Conflict(new { message = "Spotify is disabled on this server." });
        if (string.IsNullOrWhiteSpace(body.Artist) || body.AlbumIds is not { Count: > 0 })
            return Results.BadRequest(new { message = "artist and albumIds are required" });
        var (clientId, clientSecret) = await credentials.ResolveAsync(ct);
        if (string.IsNullOrWhiteSpace(clientId) || string.IsNullOrWhiteSpace(clientSecret))
            return Results.Conflict(new { message = "Spotify is not configured." });

        // The edition with the most tracks wins, as for Deezer editions.
        SpotifyAlbumDetail? best = null;
        try
        {
            foreach (var id in body.AlbumIds.Where(i => !string.IsNullOrWhiteSpace(i)).Distinct().Take(5))
            {
                var detail = await spotify.GetAlbumAsync(clientId, clientSecret, id, ct);
                if (detail is not null && (best is null || detail.Tracks.Count > best.Tracks.Count)) best = detail;
            }
        }
        catch (Exception ex) when (ex is ProviderRateLimitedException or HttpRequestException
            or OperationCanceledException or InvalidOperationException or System.Text.Json.JsonException)
        {
            if (ct.IsCancellationRequested) throw;
            return Results.Json(new { message = "Spotify could not be read right now." }, statusCode: StatusCodes.Status503ServiceUnavailable);
        }
        if (best is null || best.Tracks.Count == 0 || string.IsNullOrWhiteSpace(best.Name))
            return Results.NotFound(new { message = "Spotify did not return this album's tracklist." });

        // Spotify track ids are not Deezer ids, so the tracks carry none.
        var tracks = best.Tracks.Select(t => new DeezerAlbumTrackItem(t.DiscNumber, t.TrackNumber, t.Title, t.DurationMs, null)).ToList();
        var asDetail = new DeezerAlbumDetail(best.Id, best.Name, best.Artist, best.Year, best.ImageUrl, tracks);
        var budget = Math.Max(1, options.Value.ArtistRequestMaxTracks);
        var kind = ArtistDiscography.KindOf(body.Kind);
        var result = await queuer.QueueTracklistAsync(user.UserId, body.Artist.Trim(), asDetail,
            EnrichmentProvider.SpotifyAPI, kind, WishlistItemOrigin.ArtistRequest, budget, true, ct);
        var queued = result.Queued + result.Requeued;
        var started = queued > 0 && jobs.TryStartJob(JobType.Download, out _, out _);
        return Results.Ok(new
        {
            queued, capped = result.Capped, alreadyOwned = result.AlreadyOwned,
            alreadyQueued = result.AlreadyQueued, jobStarted = started, title = result.Title, error = result.Error,
        });
    }

    internal static async Task<IResult> ListMasters(
        [AsParameters] CatalogReleaseQuery query, ICatalogQueryService catalog, CancellationToken ct) =>
        Results.Ok(await catalog.ListMastersAsync(query, ct));

    internal static async Task<IResult> GetMaster(int id, ICatalogQueryService catalog, ICatalogFetcher fetcher, CancellationToken ct)
    {
        var dto = await catalog.GetMasterAsync(id, ct);
        if (dto is null) return Results.NotFound();
        await RefreshDetailAsync(token => fetcher.EnsureMasterAsync(dto.DiscogsId, withVersions: true, ct: token), ct);
        return Results.Ok(await catalog.GetMasterAsync(id, ct));
    }

    internal static async Task<IResult> ListReleases(
        [AsParameters] CatalogReleaseQuery query, ICatalogQueryService catalog, CancellationToken ct) =>
        Results.Ok(await catalog.ListReleasesAsync(query, ct));

    internal static Task<IResult> GetRelease(int id, ICatalogQueryService catalog, ICatalogFetcher fetcher, CancellationToken ct) =>
        GetReleaseWithBudget(id, catalog, fetcher, ct, DetailTimeout);

    internal static async Task<IResult> GetReleaseWithBudget(int id, ICatalogQueryService catalog, ICatalogFetcher fetcher, CancellationToken ct, TimeSpan timeout)
    {
        var dto = await catalog.GetReleaseAsync(id, ct);
        if (dto is null) return Results.NotFound();
        await RefreshDetailAsync(token => fetcher.RefreshReleaseDetailAsync(dto.DiscogsId, token, ct), ct, timeout);
        return Results.Ok(await catalog.GetReleaseAsync(id, ct));
    }

    internal static async Task<IResult> ListTracks(
        [AsParameters] CatalogListQuery query, ICatalogQueryService catalog, CancellationToken ct) =>
        Results.Ok(await catalog.ListTracksAsync(query, ct));

    internal static async Task<IResult> ListStyles(
        [AsParameters] CatalogListQuery query, ICatalogQueryService catalog, CancellationToken ct) =>
        Results.Ok(await catalog.ListStylesAsync(query, ct));

    internal static async Task<IResult> GetFacets(ICatalogQueryService catalog, CancellationToken ct) =>
        Results.Ok(await catalog.GetFacetsAsync(ct));

    internal static async Task<IResult> FindLibraryArtist(
        [FromQuery] string? name, ICatalogQueryService catalog, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(name))
            return Results.BadRequest(new { message = "name is required" });
        var id = await catalog.FindArtistForLibraryNameAsync(name.Trim(), ct);
        return id is null ? Results.NotFound() : Results.Ok(new { id });
    }

    internal static async Task<IResult> GetAvailability(
        int id, ICatalogAcquisitionService acquisition, CancellationToken ct)
    {
        var dto = await acquisition.GetAvailabilityAsync(id, ct);
        return dto is null ? Results.NotFound() : Results.Ok(dto);
    }

    public sealed record CatalogAcquireTrackRequest(int Sequence, string? Position = null);

    public sealed record CatalogAcquireRequest(
        string? ProviderEditionId = null,
        IReadOnlyList<CatalogAcquireTrackRequest>? Tracks = null);

    internal static async Task<IResult> Acquire(
        int id,
        CatalogAcquireRequest? body,
        ICatalogAcquisitionService acquisition,
        CatalogTrackAcquisitionService trackAcquisition,
        ICurrentUserAccessor currentUser,
        CancellationToken ct)
    {
        // Null or empty Tracks keeps the legacy scored-edition path. Only a non-empty
        // position list uses CatalogTrackAcquisitionService.
        if (body?.Tracks is { Count: > 0 })
        {
            if (string.IsNullOrWhiteSpace(body.ProviderEditionId))
            {
                return Results.BadRequest(new CatalogAcquireResultDto(
                    "invalid", 0, null, "providerEditionId is required when tracks are specified.", []));
            }

            var positions = body.Tracks.Select(t => new CatalogTrackPosition(t.Sequence, t.Position)).ToList();
            var trackResult = await trackAcquisition.AcquireAsync(
                currentUser.UserId, id, new(body.ProviderEditionId, positions), ct);
            var mapped = new CatalogAcquireResultDto(
                trackResult.Status,
                trackResult.Queued,
                body.ProviderEditionId,
                TrackAcquireMessage(trackResult),
                [],
                trackResult.AlreadyOwned,
                trackResult.AlreadyQueued,
                trackResult.Capped,
                trackResult.Tracks.Select(t => new CatalogAcquireTrackOutcomeDto(
                    t.Sequence, t.Position, t.Title, t.Status, t.Reason)).ToList());

            return mapped.Status switch
            {
                "not-found" => Results.NotFound(mapped),
                "unavailable" => Results.Conflict(mapped),
                _ => Results.Ok(mapped),
            };
        }

        var result = await acquisition.AcquireAsync(currentUser.UserId, id, body?.ProviderEditionId, ct);
        return result.Status switch
        {
            "not-found" => Results.NotFound(result),
            "unavailable" => Results.Conflict(result),
            _ => Results.Ok(result),
        };
    }

    private static string? TrackAcquireMessage(CatalogTrackAcquireResult result) => result.Status switch
    {
        "queued" => result.Queued == 1 ? "1 track queued" : $"{result.Queued} tracks queued",
        "partial" => $"{result.Queued} queued · {result.AlreadyOwned} owned · {result.AlreadyQueued} already queued",
        "unavailable" => "No tracks could be queued for this edition.",
        _ => null,
    };

    /// <summary>
    /// Streams a downloaded catalog image from <c>Discogs:ImageDirectory</c> + <see cref="CatalogImage.LocalPath"/>.
    /// Local image URLs on DTOs use <c>/api/catalog/images/{id}</c>.
    /// </summary>
    internal static async Task<IResult> GetImage(
        int id,
        MusicHoarderDbContext db,
        IOptions<DiscogsOptions> options,
        HttpContext http,
        CancellationToken ct)
    {
        var image = await db.CatalogImages.AsNoTracking()
            .FirstOrDefaultAsync(i => i.Id == id, ct);
        if (image is null
            || image.Status != CatalogImageStatus.Downloaded
            || string.IsNullOrWhiteSpace(image.LocalPath))
        {
            return Results.NotFound();
        }

        var root = options.Value.ImageDirectory;
        var fullPath = Path.IsPathRooted(image.LocalPath)
            ? image.LocalPath
            : Path.Combine(root, image.LocalPath);
        if (!File.Exists(fullPath))
            return Results.NotFound();

        http.Response.Headers.CacheControl = "private, max-age=604800";
        var contentType = string.IsNullOrWhiteSpace(image.ContentType) ? "application/octet-stream" : image.ContentType;
        return Results.File(fullPath, contentType: contentType);
    }
}
