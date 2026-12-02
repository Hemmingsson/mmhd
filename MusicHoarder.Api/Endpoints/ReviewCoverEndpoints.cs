using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using MusicHoarder.Api.AppleMusic;
using MusicHoarder.Api.Artwork;
using MusicHoarder.Api.Auth.EndpointFilters;
using MusicHoarder.Api.Deezer;
using MusicHoarder.Api.Discogs;
using MusicHoarder.Api.Enrichment;
using MusicHoarder.Api.Persistence;
using MusicHoarder.Api.Spotify;

namespace MusicHoarder.Api.Endpoints;

internal static class ReviewCoverEndpoints
{
    internal static void Map(IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/songs/{id:int}/review-cover").RequireAdmin();
        group.MapGet("/embedded", Embedded);
        group.MapGet("/{provider}", Provider);
    }

    private static async Task<IResult> Embedded(int id, MusicHoarderDbContext db,
        IEmbeddedPictureReader reader, ICoverThumbnailService thumbnails, CancellationToken ct)
    {
        var path = await db.Songs.Where(s => s.Id == id && !s.IsSynthetic && s.DeletedAtUtc == null)
            .Select(s => s.SourcePath).SingleOrDefaultAsync(ct);
        if (path is null) return Results.NotFound();
        var thumb = thumbnails.TryGetCachedThumbnail(path, 128);
        if (thumb is null)
        {
            var picture = reader.ReadFront(path);
            if (picture is null || CoverArtResolver.SniffImageMime(picture.Data) is not { } mime) return Results.NotFound();
            thumb = await thumbnails.GetThumbnailAsync(new ResolvedCover { Bytes = picture.Data, ContentType = mime }, path, 128, ct);
        }
        return thumb?.FilePath is { } file ? Results.File(file, thumb.ContentType) : Results.NotFound();
    }

    // Older attempts predate stored artwork URLs. Resolve only against that candidate's service.
    private static async Task<IResult> Provider(int id, EnrichmentProvider provider, MusicHoarderDbContext db,
        IAppleMusicCatalogService apple, IDeezerCatalogService deezer, ISpotifyCatalogSearchService spotify,
        ISpotifyAppCredentialsProvider credentials, IDiscogsClient discogs, CancellationToken ct)
    {
        var json = await db.Songs.Where(s => s.Id == id && s.DeletedAtUtc == null)
            .SelectMany(s => s.ProviderAttempts).Where(a => a.Provider == provider)
            .Select(a => a.MatchedDataJson).FirstOrDefaultAsync(ct);
        if (json is null) return Results.NotFound();
        var c = JsonSerializer.Deserialize<EnrichmentProviderResult>(json);
        if (c is null) return Results.NotFound();
        bool Same(string? a, string? b) => !string.IsNullOrWhiteSpace(a) && string.Equals(a.Trim(), b?.Trim(), StringComparison.OrdinalIgnoreCase);
        var query = $"{c.Artist} {c.Title}";
        string? url = null;
        switch (provider)
        {
            case EnrichmentProvider.AppleMusic:
                url = (await apple.SearchTracksAsync(query, ct)).FirstOrDefault(t =>
                    Same(c.Title, t.Title) && Same(c.Artist, t.Artist) && Same(c.Album, t.AlbumName))?.CoverUrl;
                break;
            case EnrichmentProvider.Deezer:
                url = (await deezer.SearchTracksAsync(query, ct)).FirstOrDefault(t =>
                    Same(c.Title, t.Title) && Same(c.Artist, t.Artist) && Same(c.Album, t.AlbumName))?.CoverUrl;
                break;
            case EnrichmentProvider.SpotifyAPI when c.SpotifyId is { } trackId:
                var (client, secret) = await credentials.ResolveAsync(ct);
                if (!string.IsNullOrEmpty(client) && !string.IsNullOrEmpty(secret))
                    url = (await spotify.GetTrackAsync(client, secret, trackId, ct))?.AlbumArtUrl;
                break;
            case EnrichmentProvider.Discogs when c.DiscogsReleaseId is { } releaseId:
                var release = await discogs.GetReleaseAsync(releaseId, ct);
                url = release?.Value.Images?.FirstOrDefault()?.Uri;
                break;
        }
        return Results.Ok(new { coverUrl = url });
    }
}
