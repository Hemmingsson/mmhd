using MusicHoarder.Api.Catalog;
using MusicHoarder.Api.Catalog.Query;
using MusicHoarder.Api.Persistence;

namespace MusicHoarder.Api.Tests.Catalog.Query;

public class SearchOwnedFirstTests
{
    [Fact]
    public async Task SearchPagesRespectViewerOwnership()
    {
        var options = CatalogTestKit.SharedOptions();
        await using var seed = new MusicHoarderDbContext(options);
        var graph = CatalogTestKit.SeedDiscogsOnlyRelease(seed);
        for (var i = 0; i < 7; i++)
        {
            var release = new CatalogRelease { DiscogsId = 5000 + i, Title = $"Search {i}", TitleKey = $"search{i}", Year = 2000 + i };
            seed.CatalogReleases.Add(release);
            if (i % 3 != 0) CatalogTestKit.AddOwnedSong(seed, i % 2 == 0 ? CatalogTestKit.OwnerA : CatalogTestKit.OwnerB, release, "Track");
        }
        await seed.SaveChangesAsync();
        foreach (var owner in new[] { CatalogTestKit.OwnerA, CatalogTestKit.OwnerB })
        {
            await using var db = CatalogTestKit.ContextOn(options, owner);
            var query = new CatalogQueryService(db);
            var items = new List<CatalogReleaseCardDto>();
            for (var page = 1; page <= 4; page++)
                items.AddRange((await query.ListReleasesAsync(new(Q: "Search", Page: page, PageSize: 2))).Items);
            Assert.Equal(7, items.Count);
            Assert.Equal(7, items.Select(x => x.Id).Distinct().Count());
            Assert.Equal(items.Select(x => x.Owned).OrderByDescending(x => x), items.Select(x => x.Owned));
            Assert.Equal(owner == CatalogTestKit.OwnerA ? new long[] { 5002, 5004 } : [5001, 5005], items.Where(x => x.Owned).Select(x => x.DiscogsId));
        }
    }
}
