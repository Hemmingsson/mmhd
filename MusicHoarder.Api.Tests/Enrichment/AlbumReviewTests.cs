using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using MusicHoarder.Api.Endpoints;
using MusicHoarder.Api.Options;
using MusicHoarder.Api.Persistence;
using MusicHoarder.Api.Review;
using MusicHoarder.Api.Tests.Catalog;

namespace MusicHoarder.Api.Tests.Enrichment;

public class AlbumReviewTests
{
    private static SongMetadata File(int id, string title, string artist) => new()
    {
        Id = id, OwnerUserId = CatalogTestKit.OwnerA,
        Title = title, Artist = artist, Album = "Original", AlbumArtist = "Various Artists",
        SourcePath = $"/source/{id}.flac", FileName = $"{id}.flac", Extension = ".flac",
        FileSizeBytes = 100, IndexedAtUtc = DateTime.UtcNow, LastModifiedUtc = DateTime.UtcNow,
        EnrichmentStatus = EnrichmentStatus.NeedsReview,
    };

    [Fact]
    public void Compilation_needs_distinct_track_artist_and_version_and_unique_files()
    {
        var release = new ReviewRelease("apple", 1, "004", "Various Artists", 2021, null, null, null, [
            new("Asc", "Egor Vinogradov", 1, 1, 180, null),
            new("Asc", "Another artist", 1, 2, 180, null),
            new("Mix Of Action", "Second", 1, 3, 180, null),
            new("Foreplay", "Third", 1, 4, 180, null)]);
        var first = File(1, "Asc", "Egor Vinogradov");
        first.CaptureOriginalMetadata();
        first.Artist = "Wrong guess";
        var tooShort = File(6, "Asc", "Another artist");
        tooShort.DurationSeconds = 150;
        var files = AlbumReview.Preview(release, [
            first, File(2, "Mix Of Action", "Second"), File(3, "Mix Of Action", "Second"),
            File(4, "Foreplay (live)", "Third"), File(5, "Foreplay", "Third"), tooShort]).Files;
        Assert.Equal(new int?[] { 0, null, null, null, 3, null }, files.Select(f => f.TrackIndex));
    }

    [Fact]
    public async Task Approval_validates_the_preview_and_saves_only_checked_matches()
    {
        await using var db = CatalogTestKit.NewContext(CatalogTestKit.OwnerA);
        var graph = CatalogTestKit.SeedDiscogsOnlyRelease(db);
        var id = graph.Release.DiscogsId;
        db.Songs.AddRange(File(1, "Lyot (Reduce)", "Basic Channel"), File(2, "Lyot (Exduce)", "Basic Channel"),
            File(3, "No such track", "Basic Channel"));
        await db.SaveChangesAsync();
        int[] ids = [1, 2, 3];
        var options = Microsoft.Extensions.Options.Options.Create(new MusicEnricherOptions());
        var request = new AlbumReviewEndpoints.ReviewRequest(ids);
        var result = await AlbumReviewEndpoints.Preview("discogs", id, request, null!, options, db, default);
        var preview = Assert.IsType<AlbumPreview>(((IValueHttpResult)result).Value);
        Assert.Equal(2, preview.Release.Tracks.Length);
        Assert.Equal("BC-02", preview.Release.CatalogNumber);
        request = request with { Version = preview.Version, ApproveIds = [1, 3] };
        result = await AlbumReviewEndpoints.Approve("discogs", id, request, null!, options, db, default);
        Assert.Equal(400, ((IStatusCodeHttpResult)result).StatusCode);
        var changed = await db.Songs.SingleAsync(s => s.Id == 1);
        changed.Label = "Another reviewer corrected this";
        await db.SaveChangesAsync();
        request = request with { ApproveIds = [1], Label = "Edited label", CatalogNumber = "BC-02" };
        result = await AlbumReviewEndpoints.Approve("discogs", id, request, null!, options, db, default);
        Assert.Equal(409, ((IStatusCodeHttpResult)result).StatusCode);
        result = await AlbumReviewEndpoints.Preview("discogs", id, request, null!, options, db, default);
        preview = Assert.IsType<AlbumPreview>(((IValueHttpResult)result).Value);
        result = await AlbumReviewEndpoints.Approve("discogs", id, request with { Version = preview.Version }, null!, options, db, default);
        Assert.Equal(200, ((IStatusCodeHttpResult)result).StatusCode);
        db.ChangeTracker.Clear();
        var saved = await db.Songs.OrderBy(s => s.Id).ToListAsync();
        Assert.True(saved[0].IsManuallyApproved);
        Assert.Equal(id, saved[0].DiscogsReleaseId);
        Assert.Equal("Lyot Rmx", saved[0].Album);
        Assert.Equal("Original", saved[0].OriginalAlbum);
        Assert.Equal("Edited label", saved[0].Label);
        Assert.Equal("BC-02", saved[0].CatalogNumber);
        Assert.All(saved.Skip(1), song => Assert.Equal(EnrichmentStatus.NeedsReview, song.EnrichmentStatus));
    }
}
