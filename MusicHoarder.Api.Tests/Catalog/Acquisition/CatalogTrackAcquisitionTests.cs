using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using MusicHoarder.Api.Artists;
using MusicHoarder.Api.Catalog;
using MusicHoarder.Api.Catalog.Acquisition;
using MusicHoarder.Api.Deezer;
using MusicHoarder.Api.Options;
using MusicHoarder.Api.Persistence;
using MusicHoarder.Api.Tests.Artists;

namespace MusicHoarder.Api.Tests.Catalog.Acquisition;

public class CatalogTrackAcquisitionTests
{
    [Fact]
    public async Task PartialEditionQueuesFour()
    {
        await using var db = CatalogTestKit.NewContext();
        var (id, provider) = Seed(db);
        var release = await db.CatalogReleases.SingleAsync(r => r.Id == id);
        for (var n = 1; n <= 4; n++) CatalogTestKit.AddOwnedSong(db, CatalogTestKit.OwnerA, release, $"Track {n}");
        for (var n = 5; n <= 6; n++) db.WishlistItems.Add(new WishlistItem { OwnerUserId = CatalogTestKit.OwnerA,
            DeezerTrackId = n.ToString(), Title = $"Track {n}", Artist = "Basic Channel" });
        await db.SaveChangesAsync();
        var result = await Service(db, provider).AcquireAsync(CatalogTestKit.OwnerA, id, new("55"));
        Assert.Equal(4, result.Queued);
        Assert.Equal(4, result.AlreadyOwned);
        Assert.Equal(2, result.AlreadyQueued);
        Assert.Equal(6, await db.WishlistItems.CountAsync());
    }

    [Fact]
    public async Task SelectedTracksStaySelected()
    {
        await using var db = CatalogTestKit.NewContext();
        var (id, provider) = Seed(db);
        var service = Service(db, provider);
        var one = await service.AcquireAsync(CatalogTestKit.OwnerA, id, new("55", [new(2, "2")]));
        Assert.Equal(1, one.Queued);
        var selected = await service.AcquireAsync(CatalogTestKit.OwnerA, id, new("55", [new(4, "4"), new(8, "8")]));
        Assert.Equal(2, selected.Queued);
        Assert.Equal(new[] { "2", "4", "8" }, await db.WishlistItems.OrderBy(w => w.DeezerTrackId).Select(w => w.DeezerTrackId).ToArrayAsync());
        var foreign = await service.AcquireAsync(CatalogTestKit.OwnerA, id, new("55", [new(2, "foreign")]));
        Assert.Equal("unresolved", Assert.Single(foreign.Tracks).Status);
    }

    [Fact]
    public async Task RetriesConverge()
    {
        await using var db = CatalogTestKit.NewContext();
        var (id, provider) = Seed(db);
        var service = Service(db, provider);
        var request = new CatalogTrackAcquireRequest("55", [new(3, "3")]);
        var first = service.AcquireAsync(CatalogTestKit.OwnerA, id, request);
        var second = service.AcquireAsync(CatalogTestKit.OwnerA, id, request);
        var results = await Task.WhenAll(first, second);
        Assert.Equal(1, results.Sum(r => r.Queued));
        Assert.Equal(1, results.Sum(r => r.AlreadyQueued));
        Assert.Equal(1, await db.WishlistItems.CountAsync(w =>
            w.OwnerUserId == CatalogTestKit.OwnerA && w.DeezerTrackId == "3"));
        var retry = await service.AcquireAsync(CatalogTestKit.OwnerA, id, request);
        Assert.Equal(0, retry.Queued);
        Assert.Equal(1, retry.AlreadyQueued);
        await using var dbB = CatalogTestKit.NewContext(CatalogTestKit.OwnerB);
        var (idB, providerB) = Seed(dbB);
        var other = await Service(dbB, providerB).AcquireAsync(CatalogTestKit.OwnerB, idB, request);
        Assert.Equal(1, other.Queued);
    }

    [Fact]
    public async Task SecondSubsetDoesNotInflateAlreadyQueuedFromPriorTrack()
    {
        await using var db = CatalogTestKit.NewContext();
        var (id, provider) = Seed(db);
        var service = Service(db, provider);
        var first = await service.AcquireAsync(CatalogTestKit.OwnerA, id, new("55", [new(1, "1")]));
        Assert.Equal(1, first.Queued);
        Assert.Equal("queued", Assert.Single(first.Tracks).Status);

        var second = await service.AcquireAsync(CatalogTestKit.OwnerA, id, new("55", [new(2, "2")]));
        Assert.Equal(1, second.Queued);
        Assert.Equal(0, second.AlreadyQueued);
        var secondOutcome = Assert.Single(second.Tracks);
        Assert.Equal(2, secondOutcome.Sequence);
        Assert.Equal("queued", secondOutcome.Status);
    }

    [Fact]
    public async Task ReconcileAfterQueuerNeverNegativeQueued()
    {
        await using var db = CatalogTestKit.NewContext();
        var (id, provider) = Seed(db);
        var release = await db.CatalogReleases.SingleAsync(r => r.Id == id);
        for (var n = 1; n <= 3; n++)
        {
            db.WishlistItems.Add(new WishlistItem
            {
                OwnerUserId = CatalogTestKit.OwnerA,
                DeezerTrackId = n.ToString(),
                Title = $"Track {n}",
                Artist = release.ArtistDisplay ?? "Basic Channel",
                Status = WishlistItemStatus.Pending,
            });
        }
        await db.SaveChangesAsync();

        var result = await Service(db, provider).AcquireAsync(CatalogTestKit.OwnerA, id, new("55", [new(5, "5")]));
        Assert.True(result.Queued >= 0);
        Assert.Equal(1, result.Queued);
        Assert.Equal(0, result.AlreadyQueued);
        Assert.Equal("queued", Assert.Single(result.Tracks).Status);
    }

    [Fact]
    public async Task OwnedOnAlbumWithoutDiscogsReleaseId_IsAlreadyOwned()
    {
        await using var db = CatalogTestKit.NewContext();
        var (id, provider) = Seed(db);
        var release = await db.CatalogReleases.SingleAsync(r => r.Id == id);
        db.Songs.Add(new SongMetadata
        {
            OwnerUserId = CatalogTestKit.OwnerA,
            SourcePath = "/src/owned.flac",
            FileName = "owned.flac",
            Extension = ".flac",
            FileSizeBytes = 1,
            LastModifiedUtc = DateTime.UtcNow,
            IndexedAtUtc = DateTime.UtcNow,
            Title = "Track 3",
            Artist = release.ArtistDisplay ?? "Basic Channel",
            AlbumArtist = release.ArtistDisplay,
            Album = release.Title,
            DiscNumber = 1,
            TrackNumber = 3,
            EnrichmentStatus = EnrichmentStatus.Matched,
            DiscogsReleaseId = null,
        });
        await db.SaveChangesAsync();

        var result = await Service(db, provider).AcquireAsync(CatalogTestKit.OwnerA, id, new("55", [new(3, "3")]));
        Assert.Equal(0, result.Queued);
        Assert.Equal(1, result.AlreadyOwned);
        Assert.Equal("already-owned", Assert.Single(result.Tracks).Status);
        Assert.Empty(db.WishlistItems);
    }

    [Fact]
    public async Task SubsetAcquireParentheticalRemix_QueuesRemixNotUnresolved()
    {
        await using var db = CatalogTestKit.NewContext();
        var (id, provider) = SeedParentheticalPair(db);
        var result = await Service(db, provider).AcquireAsync(
            CatalogTestKit.OwnerA, id, new("55", [new(2, "2")]));
        var outcome = Assert.Single(result.Tracks);
        Assert.Equal(2, outcome.Sequence);
        Assert.Equal("queued", outcome.Status);
        Assert.Equal(1, result.Queued);
        var item = Assert.Single(db.WishlistItems);
        Assert.Equal("102", item.DeezerTrackId);
        Assert.Equal("Energy Flash (Remix)", item.Title);
    }

    [Fact]
    public async Task SubsetAcquireBothParentheticalVersions_QueuesBothWithDistinctIds()
    {
        await using var db = CatalogTestKit.NewContext();
        var (id, provider) = SeedParentheticalPair(db);
        var service = Service(db, provider);
        var both = await service.AcquireAsync(CatalogTestKit.OwnerA, id, new("55", [new(1, "1"), new(2, "2")]));
        Assert.Equal(2, both.Queued);
        Assert.Equal(2, both.Tracks.Count(t => t.Status == "queued"));
        Assert.Equal(new[] { "101", "102" },
            await db.WishlistItems.OrderBy(w => w.DeezerTrackId).Select(w => w.DeezerTrackId).ToArrayAsync());

        var remixAfterOriginal = await service.AcquireAsync(CatalogTestKit.OwnerA, id, new("55", [new(2, "2")]));
        Assert.Equal(0, remixAfterOriginal.Queued);
        Assert.Equal(1, remixAfterOriginal.AlreadyQueued);
        Assert.Equal("already-queued", Assert.Single(remixAfterOriginal.Tracks).Status);
    }

    [Fact]
    public async Task SubsetAcquireRemixWhileOriginalInFlight_DoesNotTreatRemixAsAlreadyQueued()
    {
        await using var db = CatalogTestKit.NewContext();
        var (id, provider) = SeedParentheticalPair(db);
        db.WishlistItems.Add(new WishlistItem
        {
            OwnerUserId = CatalogTestKit.OwnerA,
            DeezerTrackId = "101",
            Title = "Energy Flash",
            Artist = "Basic Channel",
            Status = WishlistItemStatus.Pending,
        });
        await db.SaveChangesAsync();

        var result = await Service(db, provider).AcquireAsync(
            CatalogTestKit.OwnerA, id, new("55", [new(2, "2")]));
        Assert.Equal(1, result.Queued);
        Assert.Equal(0, result.AlreadyQueued);
        Assert.Equal("queued", Assert.Single(result.Tracks).Status);
        Assert.Equal(2, await db.WishlistItems.CountAsync());
    }

    [Fact]
    public async Task VinylSideWithNullTrackNumber_QueuesByTitleNotUnresolved()
    {
        await using var db = CatalogTestKit.NewContext();
        var (id, provider) = SeedVinylSideA(db);
        var result = await Service(db, provider).AcquireAsync(
            CatalogTestKit.OwnerA, id, new("55", [new(1, "A")]));
        var outcome = Assert.Single(result.Tracks);
        Assert.Equal("queued", outcome.Status);
        Assert.Equal(1, result.Queued);
        Assert.Equal("201", Assert.Single(db.WishlistItems).DeezerTrackId);
    }

    [Fact]
    public async Task VinylSideBNullTrackNumber_SingleDiscDeezer_QueuesByTitleNotUnresolved()
    {
        await using var db = CatalogTestKit.NewContext();
        var (id, provider) = SeedVinylSideB(db);
        var result = await Service(db, provider).AcquireAsync(
            CatalogTestKit.OwnerA, id, new("55", [new(1, "B")]));
        var outcome = Assert.Single(result.Tracks);
        Assert.Equal("queued", outcome.Status);
        Assert.Equal(1, result.Queued);
        Assert.Equal("202", Assert.Single(db.WishlistItems).DeezerTrackId);
    }

    [Fact]
    public async Task UnresolvedTracksStayVisible()
    {
        await using var db = CatalogTestKit.NewContext();
        var (id, provider) = Seed(db);
        var album = provider.Albums["55"];
        provider.Albums["55"] = album with { Tracks = album.Tracks.Where(t => t.TrackNumber != 8).ToArray() };
        var service = Service(db, provider);
        var wrong = await service.AcquireAsync(CatalogTestKit.OwnerA, id, new("wrong", [new(1, "1")]));
        Assert.Equal("unresolved", Assert.Single(wrong.Tracks).Status);
        var partial = await service.AcquireAsync(CatalogTestKit.OwnerA, id, new("55", [new(1, "1"), new(8, "8")]));
        Assert.Equal(1, partial.Queued);
        Assert.Contains(partial.Tracks, t => t.Sequence == 8 && t.Status == "unresolved");
        Assert.Single(db.WishlistItems);
    }

    internal static CatalogTrackAcquisitionService Service(MusicHoarderDbContext db, CatalogFakeDeezer provider)
    {
        var options = Microsoft.Extensions.Options.Options.Create(new MusicEnricherOptions { ArtistRequestMaxTracks = 100 });
        var queuer = new ArtistReleaseQueuer(db, provider, new ArtistTestKit.NoIdentities(), options,
            NullLogger<ArtistReleaseQueuer>.Instance);
        return new(db, provider, queuer, options);
    }

    internal static (int Id, CatalogFakeDeezer Provider) SeedVinylSideA(MusicHoarderDbContext db)
    {
        var graph = CatalogTestKit.SeedDiscogsOnlyRelease(db);
        db.CatalogTracks.RemoveRange(db.CatalogTracks);
        db.SaveChanges();
        db.CatalogTracks.Add(new CatalogTrack
        {
            ReleaseId = graph.Release.Id, Sequence = 1, Position = "A", Type = "track",
            Title = "Berghain", TitleKey = "berghain", DiscNumber = 1, TrackNumber = null, DurationSeconds = 420,
        });
        db.SaveChanges();
        var provider = new CatalogFakeDeezer();
        provider.Albums["55"] = new("55", graph.Release.Title, graph.Release.ArtistDisplay, 2000, null,
        [
            new DeezerAlbumTrackItem(1, 1, "Berghain", 420000, "201"),
        ]);
        return (graph.Release.Id, provider);
    }

    internal static (int Id, CatalogFakeDeezer Provider) SeedVinylSideB(MusicHoarderDbContext db)
    {
        var graph = CatalogTestKit.SeedDiscogsOnlyRelease(db);
        db.CatalogTracks.RemoveRange(db.CatalogTracks);
        db.SaveChanges();
        db.CatalogTracks.Add(new CatalogTrack
        {
            ReleaseId = graph.Release.Id, Sequence = 1, Position = "B", Type = "track",
            Title = "Panoramabar", TitleKey = "panoramabar", DiscNumber = 2, TrackNumber = null, DurationSeconds = 380,
        });
        db.SaveChanges();
        var provider = new CatalogFakeDeezer();
        provider.Albums["55"] = new("55", graph.Release.Title, graph.Release.ArtistDisplay, 2000, null,
        [
            new DeezerAlbumTrackItem(1, 1, "Berghain", 420000, "201"),
            new DeezerAlbumTrackItem(1, 2, "Panoramabar", 380000, "202"),
        ]);
        return (graph.Release.Id, provider);
    }

    internal static (int Id, CatalogFakeDeezer Provider) SeedParentheticalPair(MusicHoarderDbContext db)
    {
        var graph = CatalogTestKit.SeedDiscogsOnlyRelease(db);
        db.CatalogTracks.RemoveRange(db.CatalogTracks);
        db.SaveChanges();
        db.CatalogTracks.Add(new CatalogTrack
        {
            ReleaseId = graph.Release.Id, Sequence = 1, Position = "1", Type = "track",
            Title = "Energy Flash", TitleKey = "energy flash", DiscNumber = 1, TrackNumber = 1, DurationSeconds = 180,
        });
        db.CatalogTracks.Add(new CatalogTrack
        {
            ReleaseId = graph.Release.Id, Sequence = 2, Position = "2", Type = "track",
            Title = "Energy Flash (Remix)", TitleKey = "energy flash remix", DiscNumber = 1, TrackNumber = 2,
            DurationSeconds = 200,
        });
        db.SaveChanges();
        var provider = new CatalogFakeDeezer();
        provider.Albums["55"] = new("55", graph.Release.Title, graph.Release.ArtistDisplay, 1993, null,
        [
            new DeezerAlbumTrackItem(1, 1, "Energy Flash", 180000, "101"),
            new DeezerAlbumTrackItem(1, 2, "Energy Flash (Remix)", 200000, "102"),
        ]);
        return (graph.Release.Id, provider);
    }

    internal static (int Id, CatalogFakeDeezer Provider) Seed(MusicHoarderDbContext db)
    {
        var graph = CatalogTestKit.SeedDiscogsOnlyRelease(db);
        db.CatalogTracks.RemoveRange(db.CatalogTracks);
        db.SaveChanges();
        for (var n = 1; n <= 10; n++) db.CatalogTracks.Add(new CatalogTrack {
            ReleaseId = graph.Release.Id, Sequence = n, Position = n.ToString(), Type = "track",
            Title = $"Track {n}", TitleKey = $"track {n}", DiscNumber = 1, TrackNumber = n, DurationSeconds = 180 });
        db.SaveChanges();
        var provider = new CatalogFakeDeezer();
        provider.Albums["55"] = new("55", graph.Release.Title, graph.Release.ArtistDisplay, 1993, null,
            Enumerable.Range(1, 10).Select(n => new DeezerAlbumTrackItem(1, n, $"Track {n}", 180000, n.ToString())).ToArray());
        return (graph.Release.Id, provider);
    }

    internal sealed class CatalogFakeDeezer : IDeezerCatalogService
    {
        public List<DeezerAlbumCandidate> Candidates { get; } = [];
        public Dictionary<string, DeezerAlbumDetail> Albums { get; } = new(StringComparer.Ordinal);

        public Task<DeezerCatalogTrack?> LookupByIsrcAsync(string isrc, CancellationToken ct = default) =>
            Task.FromResult<DeezerCatalogTrack?>(null);
        public Task<IReadOnlyList<DeezerCatalogTrack>> SearchTracksAsync(string query, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<DeezerCatalogTrack>>([]);
        public Task<DeezerCatalogTrack?> LookupByIdAsync(string id, CancellationToken ct = default) =>
            Task.FromResult<DeezerCatalogTrack?>(null);
        public Task<string?> SearchAlbumIdAsync(string artist, string album, CancellationToken ct = default) =>
            Task.FromResult<string?>(null);
        public Task<IReadOnlyList<DeezerAlbumCandidate>> SearchAlbumCandidatesAsync(string artist, string album, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<DeezerAlbumCandidate>>(Candidates);
        public Task<IReadOnlyList<DeezerArtistCandidate>> SearchArtistCandidatesAsync(string name, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<DeezerArtistCandidate>>([]);
        public Task<DeezerAlbumDetail?> GetAlbumAsync(string albumId, CancellationToken ct = default) =>
            Task.FromResult(Albums.GetValueOrDefault(albumId));
        public Task<DeezerPlaylistSummary?> GetPlaylistAsync(string id, CancellationToken ct = default) =>
            Task.FromResult<DeezerPlaylistSummary?>(null);
        public Task<DeezerPlaylistTracksResult> GetPlaylistTracksAsync(string id, int? maxTracks = null, CancellationToken ct = default) =>
            Task.FromResult(new DeezerPlaylistTracksResult([], true));
    }
}
