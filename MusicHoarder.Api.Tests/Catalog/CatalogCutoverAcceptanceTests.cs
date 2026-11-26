using MusicHoarder.Api.Catalog;
using MusicHoarder.Api.Catalog.Query;
using MusicHoarder.Api.Persistence;

namespace MusicHoarder.Api.Tests.Catalog;

/// <summary>
/// Outcome 9 (ejw2754h): cutover acceptance without per-projection dual-read flags — those were never shipped.
/// Shadow flag flip tests are N/A; desktop reads server catalog projections only.
/// </summary>
public class CatalogCutoverAcceptanceTests
{
    [Fact]
    public async Task SearchPagesRespectViewerOwnership()
    {
        var options = CatalogTestKit.SharedOptions();
        await using var seed = new MusicHoarderDbContext(options);
        var graph = CatalogTestKit.SeedDiscogsOnlyRelease(seed);
        CatalogTestKit.AddOwnedSong(seed, CatalogTestKit.OwnerA, graph.Release, "A");

        var extraB = new CatalogRelease { DiscogsId = 5002, Title = "Owner B pressing", Year = 1994, TitleKey = "owner b pressing" };
        seed.CatalogReleases.Add(extraB);
        seed.CatalogDiscographyEntries.Add(new CatalogDiscographyEntry
        {
            OwnerKind = CatalogDiscographyOwner.Artist,
            OwnerId = graph.Artist.Id,
            ItemKind = CatalogEntityKind.Release,
            ItemDiscogsId = extraB.DiscogsId,
            Release = extraB,
            Sequence = 2,
            Role = "Main",
        });
        CatalogTestKit.AddOwnedSong(seed, CatalogTestKit.OwnerB, extraB, "B", graph.Artist.DiscogsId);
        await seed.SaveChangesAsync();

        foreach (var (owner, ownedFirstId) in new[]
                 {
                     (CatalogTestKit.OwnerA, graph.Release.Id),
                     (CatalogTestKit.OwnerB, extraB.Id),
                 })
        {
            await using var viewer = CatalogTestKit.ContextOn(options, owner);
            var page = await new CatalogQueryService(viewer).ListReleasesAsync(new CatalogReleaseQuery(PageSize: 50));
            Assert.True(page.Items.Count >= 2);
            var ownedIndex = page.Items.ToList().FindIndex(i => i.Id == ownedFirstId);
            var otherIndex = page.Items.ToList().FindIndex(i => i.Id != ownedFirstId && i.Owned == false);
            Assert.Equal(0, ownedIndex);
            if (otherIndex >= 0)
                Assert.True(otherIndex > ownedIndex);
            Assert.True(page.Items[0].Owned);
        }
    }

    [Fact]
    public async Task CatalogReadsAreReadOnlyForQueue()
    {
        await using var db = CatalogTestKit.NewContext(CatalogTestKit.OwnerA);
        var graph = CatalogTestKit.SeedDiscogsOnlyRelease(db);
        var before = db.WishlistItems.Count();
        _ = await new CatalogQueryService(db).GetArtistAsync(graph.Artist.Id);
        _ = await new CatalogQueryService(db).GetReleaseAsync(graph.Release.Id);
        _ = await new CatalogQueryService(db).ListReleasesAsync(new CatalogReleaseQuery());
        Assert.Equal(before, db.WishlistItems.Count());
    }
}