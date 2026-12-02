using System.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using MusicHoarder.Api.AppleMusic;
using MusicHoarder.Api.Auth.EndpointFilters;
using MusicHoarder.Api.Catalog;
using MusicHoarder.Api.Enrichment;
using MusicHoarder.Api.Options;
using MusicHoarder.Api.Persistence;
using MusicHoarder.Api.Review;

namespace MusicHoarder.Api.Endpoints;

public static class AlbumReviewEndpoints
{
    public sealed record ReleaseChoice(string Source, long Id, string Title, string? Artist, string? Edition);
    public sealed record ReviewRequest(int[] SongIds, string? Version = null, int[]? ApproveIds = null,
        string? Label = null, string? CatalogNumber = null);

    public static void MapAlbumReviewEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/review/albums").RequireAdmin();
        group.AddEndpointFilter(async (context, next) =>
        {
            try { return await next(context); }
            catch (ProviderRateLimitedException ex)
            {
                context.HttpContext.Response.Headers.RetryAfter = Math.Ceiling(ex.RetryAfter.TotalSeconds).ToString(System.Globalization.CultureInfo.InvariantCulture);
                return Results.Json(new { message = "Apple Music is temporarily rate limited. Try again later or search the local Discogs catalog." }, statusCode: 429);
            }
            catch (HttpRequestException)
            {
                return Results.Json(new { message = "Could not reach the music catalog. Try again." }, statusCode: 503);
            }
        });
        group.MapGet("/search", Search);
        group.MapPost("/{source}/{id:long:min(1)}/preview", Preview);
        group.MapPost("/{source}/{id:long:min(1)}/approve", Approve);
    }

    private static async Task<IResult> Search(string q, string source, bool? byTrack, IAppleMusicCatalogService apple,
        IOptions<MusicEnricherOptions> options, MusicHoarderDbContext db, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(q) || q.Length > 512) return Results.BadRequest();
        if (source == "discogs")
        {
            var key = CatalogKeys.TitleKey(q);
            if (key.Length == 0) return Results.Ok(Array.Empty<ReleaseChoice>());
            var rows = await db.CatalogReleases.Where(r => r.Tracks.Any() &&
                (r.TitleKey.Contains(key) || r.CatalogNumberSummary != null && r.CatalogNumberSummary.ToLower().Contains(q.Trim().ToLower())))
                .OrderByDescending(r => r.TitleKey == key).ThenBy(r => r.Title).ThenBy(r => r.Id).Take(40)
                .Select(r => new { r.DiscogsId, r.Title, r.ArtistDisplay, r.Country, r.Year, r.FormatSummary, r.CatalogNumberSummary })
                .ToListAsync(ct);
            return Results.Ok(rows.Select(r => new ReleaseChoice(source, r.DiscogsId, r.Title, r.ArtistDisplay,
                string.Join(" · ", new[] { r.Year?.ToString(), r.Country, r.FormatSummary, r.CatalogNumberSummary }.Where(s => !string.IsNullOrWhiteSpace(s))))));
        }
        if (source != "apple") return Results.BadRequest();
        if (!options.Value.EnableAppleMusicProvider) return Results.BadRequest(new { message = "Apple Music is disabled. Search the local Discogs catalog." });
        if (byTrack == true)
        {
            var tracks = await apple.SearchTracksAsync(q.Trim(), ct);
            return Results.Ok(tracks.Where(t => t.CollectionId is > 0 && !string.IsNullOrWhiteSpace(t.AlbumName))
                .DistinctBy(t => t.CollectionId)
                .Select(t => new ReleaseChoice(source, t.CollectionId!.Value, t.AlbumName, null, $"{t.Title} · {t.Artist}")));
        }
        var hits = await apple.SearchAlbumCandidatesAsync("", q.Trim(), ct);
        return Results.Ok(hits.Where(h => !string.IsNullOrWhiteSpace(h.CollectionName) && long.TryParse(h.CollectionId, out _))
            .DistinctBy(h => h.CollectionId).Select(h => new ReleaseChoice(source, long.Parse(h.CollectionId), h.CollectionName!, h.ArtistName, null)));
    }

    internal static Task<IResult> Preview(string source, long id, ReviewRequest request, IAppleMusicCatalogService apple,
        IOptions<MusicEnricherOptions> options, MusicHoarderDbContext db, CancellationToken ct) =>
        Review(source, id, request, false, apple, options, db, ct);

    internal static Task<IResult> Approve(string source, long id, ReviewRequest request, IAppleMusicCatalogService apple,
        IOptions<MusicEnricherOptions> options, MusicHoarderDbContext db, CancellationToken ct) =>
        Review(source, id, request, true, apple, options, db, ct);

    private static async Task<IResult> Review(string source, long id, ReviewRequest request, bool approve, IAppleMusicCatalogService apple,
        IOptions<MusicEnricherOptions> options, MusicHoarderDbContext db, CancellationToken ct)
    {
        if (request.SongIds is not { Length: > 0 and <= 2000 } || request.SongIds.Distinct().Count() != request.SongIds.Length
            || request.Label?.Length > 512 || request.CatalogNumber?.Length > 256) return Results.BadRequest();
        var release = await LoadRelease(source, id, apple, options.Value.EnableAppleMusicProvider, db, ct);
        if (release == null) return Results.NotFound(new { message = "A complete tracklist is unavailable for this release." });
        return await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            db.ChangeTracker.Clear();
            await using var tx = approve && db.Database.IsRelational()
                ? await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct) : null;
            var songs = await db.Songs.Where(s => request.SongIds.Contains(s.Id) && s.DeletedAtUtc == null
                && s.EnrichmentStatus == EnrichmentStatus.NeedsReview && !s.IsManuallyApproved).ToListAsync(ct);
            if (songs.Count != request.SongIds.Length)
                return Results.Conflict(new { message = "The queue changed. Close this review and refresh the queue." });
            var preview = AlbumReview.Preview(release, songs);
            if (!approve) return Results.Ok(preview);
            if (preview.Version != request.Version)
                return Results.Conflict(new { message = "The files or release changed. Select the release again before approving." });
            var selected = request.ApproveIds?.ToHashSet();
            var matches = preview.Files.Where(f => selected?.Contains(f.Id) == true && f.TrackIndex.HasValue).ToDictionary(f => f.Id);
            if (selected == null || matches.Count == 0 || matches.Count != selected.Count)
                return Results.BadRequest(new { message = "Only matched tracks can be approved." });
            foreach (var song in songs)
                if (matches.TryGetValue(song.Id, out var file))
                    AlbumReview.Apply(song, release, release.Tracks[file.TrackIndex!.Value], request.Label, request.CatalogNumber);
            await db.SaveChangesAsync(ct);
            if (tx != null) await tx.CommitAsync(ct);
            return Results.Ok(new { approved = matches.Keys });
        });
    }

    private static async Task<ReviewRelease?> LoadRelease(string source, long id, IAppleMusicCatalogService apple,
        bool appleEnabled, MusicHoarderDbContext db, CancellationToken ct)
    {
        if (source == "apple" && appleEnabled)
        {
            var album = await apple.GetAlbumAsync(id.ToString(), ct);
            if (album?.Id != id.ToString() || string.IsNullOrWhiteSpace(album.Name) || string.IsNullOrWhiteSpace(album.Artist) || album.Tracks.Count == 0
                || album.ExpectedTrackCount is > 0 && album.ExpectedTrackCount != album.Tracks.Count) return null;
            return new(source, id, album.Name, album.Artist, album.Year, null, null, null,
                album.Tracks.Select(t => new ReviewReleaseTrack(t.Title ?? "", t.Artist, t.DiscNumber,
                    t.TrackNumber > 0 ? t.TrackNumber : null, t.DurationMs / 1000, null)).ToArray());
        }
        if (source != "discogs") return null;
        var row = await db.CatalogReleases.AsNoTracking().AsSplitQuery().Include(r => r.Credits).Include(r => r.Tracks)
            .Include(r => r.Labels).SingleOrDefaultAsync(r => r.DiscogsId == id, ct);
        if (row == null || string.IsNullOrWhiteSpace(row.ArtistDisplay)) return null;
        var various = row.ArtistDisplay.Equals("Various", StringComparison.OrdinalIgnoreCase) || row.ArtistDisplay.Equals("Various Artists", StringComparison.OrdinalIgnoreCase);
        var labels = row.Labels.Where(l => l.Kind == CatalogReleaseLabelKind.Label)
            .Select(l => (l.Name, Number: !string.Equals(l.CatalogNumber?.Trim(), "none", StringComparison.OrdinalIgnoreCase) ? l.CatalogNumber : null)).Distinct().ToArray();
        var tracks = row.Tracks.Where(t => t.Type == "track").OrderBy(t => t.Sequence).Select(t =>
        {
            var credits = row.Credits.Where(c => c.TrackSequence == t.Sequence && c.Kind == CatalogCreditKind.Main).OrderBy(c => c.Sequence);
            var artist = string.Join(" ", credits.Select(c => $"{c.Anv ?? c.Name} {c.Join}".Trim()));
            return new ReviewReleaseTrack(t.Title, artist.Length > 0 ? artist : various ? null : row.ArtistDisplay,
                t.DiscNumber, t.TrackNumber, t.DurationSeconds, t.Position);
        }).ToArray();
        return tracks.Length == 0 ? null : new(source, id, row.Title, various ? "Various Artists" : row.ArtistDisplay, row.Year,
            labels.Length == 1 ? labels[0].Name : null, labels.Length == 1 ? labels[0].Number : null, row.MasterDiscogsId, tracks);
    }
}
