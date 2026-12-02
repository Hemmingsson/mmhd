using Microsoft.EntityFrameworkCore;
using MusicHoarder.Api.Catalog;
using MusicHoarder.Api.Catalog.Ingestion;
using MusicHoarder.Api.Catalog.Query;
using MusicHoarder.Api.Discogs;
using MusicHoarder.Api.Persistence;
using MusicHoarder.Api.Tests.Catalog.Ingestion;

namespace MusicHoarder.Api.Tests.Catalog.Query;

public class ArtistDiscographyStableKeysTests
{
    [Fact]
    public async Task LiveRefreshKeepsStableKeys()
    {
        await using var db = CatalogTestKit.NewContext(CatalogTestKit.OwnerA);
        var graph = CatalogTestKit.SeedDiscogsOnlyRelease(db);
        var masterDiscogsId = graph.Master.DiscogsId;
        var entries = await db.CatalogDiscographyEntries
            .Where(e => e.OwnerKind == CatalogDiscographyOwner.Artist && e.OwnerId == graph.Artist.Id)
            .ToListAsync();
        db.CatalogDiscographyEntries.RemoveRange(entries);
        foreach (var role in new[] { "Main", "Remix" })
        {
            db.CatalogDiscographyEntries.Add(new CatalogDiscographyEntry
            {
                OwnerKind = CatalogDiscographyOwner.Artist,
                OwnerId = graph.Artist.Id,
                ItemKind = CatalogEntityKind.Master,
                ItemDiscogsId = masterDiscogsId,
                MasterId = graph.Master.Id,
                Role = role,
                Sequence = role == "Main" ? 0 : 1,
            });
        }
        await db.SaveChangesAsync();

        var service = new CatalogQueryService(db);
        var before = await service.GetArtistAsync(graph.Artist.Id);
        Assert.NotNull(before);
        var keysBefore = before.Discography.Select(i => i.ListKey).ToArray();
        Assert.All(keysBefore, Assert.NotNull);
        Assert.Equal(2, keysBefore.Length);
        Assert.Equal(keysBefore.Length, keysBefore.Distinct().Count());

        var ingestor = new CatalogIngestor(db, TimeProvider.System, CatalogIngestionTestKit.Monitor(CatalogIngestionTestKit.Options()));
        await ingestor.UpsertArtistDiscographyAsync(graph.Artist.Id,
        [
            new DiscogsArtistReleaseEntry(masterDiscogsId, "master", graph.Master.Title, Role: "Main", Year: graph.Master.Year, MainRelease: graph.Release.DiscogsId),
            new DiscogsArtistReleaseEntry(masterDiscogsId, "master", graph.Master.Title, Role: "Remix", Year: graph.Master.Year, MainRelease: graph.Release.DiscogsId),
        ], complete: true);

        var after = await service.GetArtistAsync(graph.Artist.Id);
        Assert.NotNull(after);
        var keysAfter = after.Discography.Select(i => i.ListKey).ToArray();
        Assert.Equal(keysBefore.OrderBy(k => k), keysAfter.OrderBy(k => k));
        Assert.Equal(keysAfter.Length, keysAfter.Distinct().Count());
        Assert.Equal(
            [
                CatalogDiscographyListKeys.Format("master", masterDiscogsId, "Main"),
                CatalogDiscographyListKeys.Format("master", masterDiscogsId, "Remix"),
            ],
            keysAfter.OrderBy(k => k));
        Assert.Equal(1, after.Discography.Select(i => i.MasterId).Distinct().Count());
        Assert.Equal(2, after.Discography.Count);
    }

    [Fact]
    public async Task CachedPathStillGreen()
    {
        var options = CatalogTestKit.SharedOptions();
        await using var seed = new MusicHoarderDbContext(options);
        var graph = CatalogTestKit.SeedDiscogsOnlyRelease(seed);
        CatalogTestKit.AddOwnedSong(seed, CatalogTestKit.OwnerA, graph.Release, "First");
        foreach (var number in new[] { 2, 3, 4 })
        {
            var release = new CatalogRelease { DiscogsId = 4000 + number, Title = $"Edition {number}", Year = 2000 + number };
            seed.CatalogReleases.Add(release);
            seed.CatalogDiscographyEntries.Add(new CatalogDiscographyEntry
            {
                OwnerKind = CatalogDiscographyOwner.Artist,
                OwnerId = graph.Artist.Id,
                ItemKind = CatalogEntityKind.Release,
                ItemDiscogsId = release.DiscogsId,
                Release = release,
                Sequence = number,
                Role = "Main",
            });
            CatalogTestKit.AddOwnedSong(seed, number == 3 ? CatalogTestKit.OwnerA : CatalogTestKit.OwnerB, release, release.Title);
        }
        await seed.SaveChangesAsync();

        foreach (var owner in new[] { CatalogTestKit.OwnerA, CatalogTestKit.OwnerB })
        {
            await using var viewer = CatalogTestKit.ContextOn(options, owner);
            var detail = await new CatalogQueryService(viewer).GetArtistAsync(graph.Artist.Id);
            Assert.NotNull(detail);
            var keys = detail.Discography.Select(i => i.ListKey).ToArray();
            Assert.All(keys, Assert.NotNull);
            Assert.Equal(keys.Length, keys.Distinct().Count());
            Assert.Equal(owner == CatalogTestKit.OwnerA ? new long[] { 4001, 4003, 4002, 4004 } : [4002, 4004, 4001, 4003],
                detail.Discography.Select(item => item.DiscogsId));
        }
    }
}