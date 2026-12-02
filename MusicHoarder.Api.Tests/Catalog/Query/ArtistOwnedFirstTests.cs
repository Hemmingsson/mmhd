using MusicHoarder.Api.Catalog;
using MusicHoarder.Api.Catalog.Query;
using MusicHoarder.Api.Persistence;

namespace MusicHoarder.Api.Tests.Catalog.Query;

public class ArtistOwnedFirstTests
{
    [Fact]
    public async Task ArtistDiscographyOrdersForViewer()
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
                OwnerKind = CatalogDiscographyOwner.Artist, OwnerId = graph.Artist.Id,
                ItemKind = CatalogEntityKind.Release, ItemDiscogsId = release.DiscogsId,
                Release = release, Sequence = number, Role = "Main",
            });
            CatalogTestKit.AddOwnedSong(seed, number == 3 ? CatalogTestKit.OwnerA : CatalogTestKit.OwnerB, release, release.Title);
        }

        foreach (var owner in new[] { CatalogTestKit.OwnerA, CatalogTestKit.OwnerB })
        {
            await using var viewer = CatalogTestKit.ContextOn(options, owner);
            var detail = await new CatalogQueryService(viewer).GetArtistAsync(graph.Artist.Id);
            Assert.NotNull(detail);
            Assert.Equal(owner == CatalogTestKit.OwnerA ? new long[] { 4001, 4003, 4002, 4004 } : [4002, 4004, 4001, 4003],
                detail.Discography.Select(item => item.DiscogsId));
            Assert.Equal(new[] { true, true, false, false }, detail.Discography.Select(item => item.Owned));
        }
    }

    [Fact]
    public async Task ArtistAliasBrowseIsReadOnly()
    {
        await using var db = CatalogTestKit.NewContext(CatalogTestKit.OwnerA);
        var graph = CatalogTestKit.SeedDiscogsOnlyRelease(db);
        var alias = new CatalogArtist { DiscogsId = 1002, Name = "BC", NameKey = "bc" };
        db.CatalogArtists.Add(alias);
        db.SaveChanges();
        db.CatalogDiscographyEntries.Add(new CatalogDiscographyEntry
        {
            OwnerKind = CatalogDiscographyOwner.Artist, OwnerId = alias.Id,
            ItemKind = CatalogEntityKind.Master, ItemDiscogsId = graph.Master.DiscogsId,
            MasterId = graph.Master.Id, Role = "Remix",
        });
        CatalogTestKit.AddOwnedSong(db, CatalogTestKit.OwnerA, graph.Release, "Owned");
        var counts = (db.Songs.Count(), db.WishlistItems.Count());
        var service = new CatalogQueryService(db);
        var original = await service.GetArtistAsync(graph.Artist.Id);
        Assert.NotNull(original);
        Assert.Equal("Main", Assert.Single(original.Discography).Role);
        var aliasId = Assert.Single(original.Aliases).Artist.Id;
        Assert.NotNull(aliasId);
        Assert.Equal(alias.Id, aliasId.Value);
        var linked = await service.GetArtistAsync(aliasId.Value);
        Assert.NotNull(linked);
        var credit = Assert.Single(linked.Discography);
        Assert.Equal("Remix", credit.Role);
        Assert.Equal(graph.Master.Id, credit.MasterId);
        Assert.Equal(counts, (db.Songs.Count(), db.WishlistItems.Count()));
    }
}
