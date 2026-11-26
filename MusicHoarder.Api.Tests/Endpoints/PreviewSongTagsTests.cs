using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;
using MusicHoarder.Api.Auth;
using MusicHoarder.Api.Endpoints;
using MusicHoarder.Api.Library;
using MusicHoarder.Api.Options;
using MusicHoarder.Api.Persistence;

namespace MusicHoarder.Api.Tests.Endpoints;

public class PreviewSongTagsTests
{
    [Fact]
    public async Task Tag_preview_elects_normalized_album_siblings_together_and_caches_by_change_stamp()
    {
        await using var db = NewContext();
        for (var i = 0; i < 5; i++)
        {
            db.Songs.Add(MatchedTrack($"Other Album {i}", album: $"Album {i}"));
        }

        var target = MatchedTrack(
            "Target track",
            album: "Shared Album",
            albumArtist: "Artist",
            year: 2019,
            releaseId: "rel-minority");
        var sibling1 = MatchedTrack(
            "Sibling 1",
            album: "shared album [Explicit]",
            albumArtist: "Artist",
            year: 2020,
            releaseId: "rel-majority");
        var sibling2 = MatchedTrack(
            "Sibling 2",
            album: "shared album [Explicit]",
            albumArtist: "Artist",
            year: 2020,
            releaseId: "rel-majority");
        db.Songs.AddRange(target, sibling1, sibling2);
        await db.SaveChangesAsync();

        var opts = Microsoft.Extensions.Options.Options.Create(new MusicEnricherOptions { EnableAlbumIdentityReconciliation = true });
        var reconciler = new RecordingReconciler(new AlbumIdentityReconciler());
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var currentStamp = "stamp-1";
        var stamp = new FakeChangeStamp(() => currentStamp);

        var first = await AlbumsEndpoints.PreviewSongTags(
            target.Id, db, CancellationToken.None, opts, reconciler, cache, stamp);

        Assert.Equal(StatusCodes.Status200OK, ((IStatusCodeHttpResult)first).StatusCode);
        var projectedFirst = ExtractProjected(first);
        Assert.Equal("rel-majority", projectedFirst.MusicBrainzReleaseId);
        Assert.Equal("2020", projectedFirst.Year);

        // Divergent spellings ("Shared Album" vs "shared album [Explicit]") landed in one 3-track group.
        var sharedGroup = Assert.Single(reconciler.Groups, g => g.Any(m => m.Id == target.Id));
        Assert.Equal(3, sharedGroup.Count);
        var callsAfterFirst = reconciler.ReconcileCalls;
        Assert.Equal(6, callsAfterFirst); // 5 unrelated albums + 1 shared album, reconciled once

        // Repeated calls under the same change stamp hit the cache without re-querying or re-reconciling.
        var second = await AlbumsEndpoints.PreviewSongTags(
            sibling1.Id, db, CancellationToken.None, opts, reconciler, cache, stamp);
        Assert.Equal(StatusCodes.Status200OK, ((IStatusCodeHttpResult)second).StatusCode);
        Assert.Equal("rel-majority", ExtractProjected(second).MusicBrainzReleaseId);
        Assert.Equal(callsAfterFirst, reconciler.ReconcileCalls);

        // When the library changes and the stamp advances, the cache slot is replaced.
        db.Songs.AddRange(
            MatchedTrack("Sibling 3", album: "Shared Album", albumArtist: "Artist", year: 2021, releaseId: "rel-new"),
            MatchedTrack("Sibling 4", album: "Shared Album", albumArtist: "Artist", year: 2021, releaseId: "rel-new"),
            MatchedTrack("Sibling 5", album: "Shared Album", albumArtist: "Artist", year: 2021, releaseId: "rel-new"));
        await db.SaveChangesAsync();
        currentStamp = "stamp-2";

        var third = await AlbumsEndpoints.PreviewSongTags(
            target.Id, db, CancellationToken.None, opts, reconciler, cache, stamp);
        Assert.Equal(StatusCodes.Status200OK, ((IStatusCodeHttpResult)third).StatusCode);
        Assert.Equal("rel-new", ExtractProjected(third).MusicBrainzReleaseId);
        Assert.Equal("2021", ExtractProjected(third).Year);
        Assert.True(reconciler.ReconcileCalls > callsAfterFirst);
    }

    [Fact]
    public async Task Tag_preview_without_change_stamp_elects_normalized_siblings_and_reflects_mutations()
    {
        await using var db = NewContext();
        for (var i = 0; i < 3; i++)
        {
            db.Songs.Add(MatchedTrack($"Other Album {i}", album: $"Album {i}"));
        }

        var target = MatchedTrack("Target track", album: "Shared Album", albumArtist: "Artist", year: 2019, releaseId: "rel-1");
        var sibling = MatchedTrack("Sibling", album: "shared album [Explicit]", albumArtist: "Artist", year: 2019, releaseId: "rel-1");
        db.Songs.AddRange(target, sibling);
        await db.SaveChangesAsync();

        var opts = Microsoft.Extensions.Options.Options.Create(new MusicEnricherOptions { EnableAlbumIdentityReconciliation = true });
        var reconciler = new RecordingReconciler(new AlbumIdentityReconciler());
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var nullStamp = new FakeChangeStamp(() => null);

        var first = await AlbumsEndpoints.PreviewSongTags(
            target.Id, db, CancellationToken.None, opts, reconciler, cache, nullStamp);
        Assert.Equal(StatusCodes.Status200OK, ((IStatusCodeHttpResult)first).StatusCode);
        Assert.Equal(1, reconciler.ReconcileCalls);
        Assert.Equal(2, Assert.Single(reconciler.Groups).Count);

        // Without a stamp we never serve stale cached elections after a write.
        db.Songs.AddRange(
            MatchedTrack("Sibling 2", album: "SHARED ALBUM", albumArtist: "Artist", year: 2022, releaseId: "rel-2"),
            MatchedTrack("Sibling 3", album: "Shared Album [Explicit]", albumArtist: "Artist", year: 2022, releaseId: "rel-2"),
            MatchedTrack("Sibling 4", album: "Shared Album", albumArtist: "Artist", year: 2022, releaseId: "rel-2"));
        await db.SaveChangesAsync();

        var second = await AlbumsEndpoints.PreviewSongTags(
            target.Id, db, CancellationToken.None, opts, reconciler, cache, nullStamp);
        Assert.Equal(StatusCodes.Status200OK, ((IStatusCodeHttpResult)second).StatusCode);
        Assert.Equal("rel-2", ExtractProjected(second).MusicBrainzReleaseId);
        Assert.Equal(5, reconciler.Groups[^1].Count);
    }

    private static WrittenTagSet ExtractProjected(IResult result)
    {
        var value = result.GetType().GetProperty("Value")!.GetValue(result)!;
        return (WrittenTagSet)value.GetType().GetProperty("Projected")!.GetValue(value)!;
    }

    private static SongMetadata MatchedTrack(
        string title,
        string album,
        string? albumArtist = null,
        int? year = 2020,
        string? releaseId = null) => new()
    {
        OwnerUserId = WellKnownUsers.OwnerId,
        SourcePath = $"/music/{title}.flac",
        FileName = $"{title}.flac",
        Extension = ".flac",
        FileSizeBytes = 1,
        LastModifiedUtc = DateTime.UtcNow,
        IndexedAtUtc = DateTime.UtcNow,
        Title = title,
        Artist = albumArtist ?? "Artist",
        AlbumArtist = albumArtist ?? "Artist",
        Album = album,
        Year = year,
        MusicBrainzReleaseId = releaseId,
        EnrichmentStatus = EnrichmentStatus.Matched,
    };

    private sealed class RecordingReconciler(IAlbumIdentityReconciler inner) : IAlbumIdentityReconciler
    {
        public int ReconcileCalls => Groups.Count;
        public List<IReadOnlyList<SongMetadata>> Groups { get; } = [];

        public AlbumIdentity Reconcile(IReadOnlyList<SongMetadata> members)
        {
            Groups.Add(members);
            return inner.Reconcile(members);
        }
    }

    private sealed class FakeChangeStamp(Func<string?> value) : ILibraryChangeStamp
    {
        public Task<string?> ComputeAsync(CancellationToken ct) => Task.FromResult(value());
    }

    private static MusicHoarderDbContext NewContext() =>
        new(new DbContextOptionsBuilder<MusicHoarderDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString("N"))
            .Options);
}