using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Caching.Memory;
using MusicHoarder.Api.Catalog;
using MusicHoarder.Api.Catalog.Query;
using MusicHoarder.Api.Catalog.Ingestion;
using MusicHoarder.Api.Tests.Catalog.Ingestion;
using MusicHoarder.Api.Tests.Catalog.Identity;
using MusicHoarder.Api.Discogs;

namespace MusicHoarder.Api.Tests.Catalog;

public class LibraryProfileTests
{
    [Fact]
    public void MusicBrainzMapsRelationshipDirectionAndAliases()
    {
        var json = System.Text.Json.Nodes.JsonNode.Parse("""
            {"annotation":"Artist description", "country":"DE", "aliases":[{"name":"Other name"}],
             "relations":[
               {"type":"member of band","direction":"forward","artist":{"id":"11111111-1111-1111-1111-111111111111","name":"Group"}},
               {"type":"member of band","direction":"backward","artist":{"id":"22222222-2222-2222-2222-222222222222","name":"Person"}},
               {"type":"official homepage","url":{"resource":"https://example.org"}}]}
            """)!.AsObject();
        var profile = MusicHoarder.Api.Enrichment.MusicBrainzWebService.MapArtistProfile(Guid.NewGuid(), json);
        Assert.Equal("Artist description", profile.Description);
        Assert.Equal("Other name", Assert.Single(profile.Aliases));
        Assert.Equal("Group", Assert.Single(profile.Relationships, r => !r.IsMember).Name);
        Assert.Equal("Person", Assert.Single(profile.Relationships, r => r.IsMember).Name);
        Assert.Equal("https://example.org", Assert.Single(profile.Links));
    }

    [Fact]
    public void MergeListsFillsAliasesMembersAndLinksWithoutReplacingDiscogsGroups()
    {
        var primary = new LibraryProfile("Artist", "Discogs bio", null, "Real name", null, null,
            [], [new("Discogs group", "https://www.discogs.com/artist/1")], ["Existing"], [], null);
        var fallback = new MusicHoarder.Api.Enrichment.MusicBrainzArtistProfile(
            "https://musicbrainz.org/artist/test", "Other bio", "SE", ["Existing", "Alias"],
            ["javascript:alert(1)", "https://example.org"], [new("Member", "https://musicbrainz.org/artist/member", true)]);
        var observation = new MusicHoarder.Api.Catalog.Selection.MusicBrainzObservation<MusicHoarder.Api.Enrichment.MusicBrainzArtistProfile>(
            fallback, new MusicHoarder.Api.Catalog.Selection.ProfileEvidence("musicbrainz", "v1", "only-source", null));
        var merged = LibraryProfiles.MergeLists(primary, observation);
        Assert.Equal("Discogs bio", merged.Profile);
        Assert.Equal("Real name", merged.RealName);
        Assert.Equal(2, merged.Variations.Count);
        Assert.Equal("Discogs group", Assert.Single(merged.Groups).Name);
        Assert.Equal("Member", Assert.Single(merged.Members!).Name);
        Assert.DoesNotContain(merged.Links, l => l.StartsWith("javascript:"));
        Assert.Contains(merged.Links, l => l.StartsWith("https://example.org", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(MusicHoarder.Api.Persistence.ArtistCatalogLinkStatus.Chosen, 200)]
    [InlineData(MusicHoarder.Api.Persistence.ArtistCatalogLinkStatus.Linked, 200)]
    [InlineData(MusicHoarder.Api.Persistence.ArtistCatalogLinkStatus.Unconfirmed, 204)]
    public async Task OnlyConfirmedDeezerIdentitySuppliesFallback(MusicHoarder.Api.Persistence.ArtistCatalogLinkStatus status, int expected)
    {
        await using var db = CatalogTestKit.NewContext();
        db.ArtistCatalogLinks.Add(new() { ArtistKey = MusicHoarder.Api.Matching.TitleNormalizer.NormalizeForSearch("Artist"),
            Status = status, DeezerArtistId = "123", PictureUrl = "https://example.org/portrait.jpg" });
        await db.SaveChangesAsync();
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var result = await LibraryProfiles.GetAsync("artist", "Artist", db, new CatalogQueryService(db),
            new CatalogIngestor(db, TimeProvider.System, CatalogIngestionTestKit.Monitor(CatalogIngestionTestKit.Options())),
            new FakeDiscogsClient(), new FakeMusicBrainz(), cache, default);
        Assert.Equal(expected, ((IStatusCodeHttpResult)result).StatusCode);
        if (expected == 200)
        {
            var profile = Assert.IsType<LibraryProfile>(((IValueHttpResult)result).Value);
            Assert.Equal("https://example.org/portrait.jpg", profile.Image);
            Assert.Contains("https://www.deezer.com/artist/123", profile.Links);
            Assert.Null(profile.DiscogsId);
        }
    }

    [Fact]
    public async Task ArtistProfileCannotBypassIdentityReviewWithANameSearch()
    {
        await using var db = CatalogTestKit.NewContext();
        var client = new FakeIdentityDiscogsClient
        {
            ThrowOnSearch = new InvalidOperationException("Profile rendering must use a reviewed identity")
        };
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var result = await LibraryProfiles.GetAsync("artist", "Unconfirmed artist", db,
            new CatalogQueryService(db), new CatalogIngestor(db, TimeProvider.System,
                CatalogIngestionTestKit.Monitor(CatalogIngestionTestKit.Options())), client, new FakeMusicBrainz(), cache, default);
        Assert.Equal(204, ((IStatusCodeHttpResult)result).StatusCode);
        Assert.Equal(0, client.RequestsSent);
    }

    [Fact]
    public async Task LabelUsesConfirmedLocalIdentityWhenSearchIsUnavailable()
    {
        await using var db = CatalogTestKit.NewContext();
        var graph = CatalogTestKit.SeedDiscogsOnlyRelease(db);
        graph.Label.Profile = "Local biography";
        await db.SaveChangesAsync();
        using var cache = new MemoryCache(new MemoryCacheOptions());

        var result = await LibraryProfiles.GetAsync("label", graph.Label.Name, db,
            new CatalogQueryService(db), new CatalogIngestor(db, TimeProvider.System,
                CatalogIngestionTestKit.Monitor(CatalogIngestionTestKit.Options())), new FakeDiscogsClient { IsEnabled = false },
            new FakeMusicBrainz(), cache, default);

        var profile = Assert.IsType<LibraryProfile>(((IValueHttpResult)result).Value);
        Assert.Equal(graph.Label.DiscogsId, profile.DiscogsId);
        Assert.Equal("Local biography", profile.Profile);
        Assert.Null(profile.Image);
    }

    [Fact]
    public async Task OpeningALabelMakesItsDiscogsLogoAvailableInTheIndex()
    {
        await using var db = CatalogTestKit.NewContext();
        var graph = CatalogTestKit.SeedDiscogsOnlyRelease(db);
        const string logo = "https://example.org/logo.jpg";
        var label = new DiscogsLabel(graph.Label.DiscogsId, graph.Label.Name, Profile: "Based in Sweden.",
            Images: [new DiscogsImage("primary", logo, null, null, 128, 128)]);
        var client = new FakeDiscogsClient();
        client.Labels[label.Id] = new(label, System.Text.Json.JsonSerializer.Serialize(label, DiscogsJson.Options));
        var catalog = new CatalogQueryService(db);
        var ingestor = new CatalogIngestor(db, TimeProvider.System,
            CatalogIngestionTestKit.Monitor(CatalogIngestionTestKit.Options()));
        using var cache = new MemoryCache(new MemoryCacheOptions());

        await LibraryProfiles.GetAsync("label", label.Name, db, catalog, ingestor, client, new FakeMusicBrainz(), cache, default);
        var index = await catalog.ListLabelsAsync(new CatalogListQuery(Q: label.Name));
        Assert.Equal(logo, Assert.Single(index.Items).ThumbnailUrl);
    }

    [Fact]
    public async Task OpeningArtistPersistsPortraitsMembersAndProfileForOfflineReads()
    {
        await using var db = CatalogTestKit.NewContext(CatalogTestKit.OwnerA);
        var graph = CatalogTestKit.SeedDiscogsOnlyRelease(db);
        CatalogTestKit.AddOwnedSong(db, CatalogTestKit.OwnerA, graph.Release, "Quadrant", graph.Artist.DiscogsId);
        var artist = new DiscogsArtist(graph.Artist.DiscogsId, graph.Artist.Name, Profile: "Berlin duo",
            Members: [new(27, "Member")], Images: [
                new("primary", "https://example.org/artist.jpg", null, null, 400, 400),
                new("secondary", null, null, "https://example.org/thumb.jpg", 150, 150)]);
        var client = new FakeDiscogsClient();
        client.Artists[artist.Id] = new(artist, System.Text.Json.JsonSerializer.Serialize(artist, DiscogsJson.Options));
        var catalog = new CatalogQueryService(db);
        var ingestor = new CatalogIngestor(db, TimeProvider.System, CatalogIngestionTestKit.Monitor(CatalogIngestionTestKit.Options()));
        using var cache = new MemoryCache(new MemoryCacheOptions());
        async Task<LibraryProfile> Open()
        {
            var response = await LibraryProfiles.GetAsync("artist", artist.Name, db, catalog, ingestor, client,
                new FakeMusicBrainz(), cache, default);
            return Assert.IsType<LibraryProfile>(((IValueHttpResult)response).Value);
        }
        await Open();
        client.Artists.Clear();
        var profile = await Open();
        Assert.Equal(1, client.ArtistCalls);
        Assert.Equal(graph.Artist.Id, profile.CatalogId);
        Assert.Equal("Berlin duo", profile.Profile);
        Assert.Equal("Member", Assert.Single(profile.Members!).Name);
        Assert.Equal(2, profile.Images!.Count);
        Assert.Equal("https://example.org/thumb.jpg", profile.Images[1].Url);
    }

    [Theory]
    [InlineData("Swedish independent label founded by [a=Example Artist] and based in Malmö, in the southern-most part of Sweden.", "SE")]
    [InlineData("Independent record label based in Germany.", "DE")]
    [InlineData("Based in Paris, France.", "FR")]
    [InlineData("Based in the United States.", "US")]
    [InlineData("Based in Malmö.", null)]
    [InlineData("The founder toured in Sweden. Distributed in France.", null)]
    [InlineData("A label working with an artist based in Sweden.", null)]
    [InlineData("Label based in France. Based in Germany.", null)]
    public void CountryRequiresExplicitLabelLocation(string profile, string? expected) =>
        Assert.Equal(expected, LibraryProfiles.CountryFromProfile(profile));

    [Fact]
    public void SearchUsesOneCompleteExactMatch()
    {
        var page = new DiscogsPage<DiscogsSearchResult>(new(1, 1, 100, 2),
            [new(5, "label", "Test Recordings"), new(6, "label", "Test")]);
        Assert.Equal(6, LibraryProfiles.UniqueExactId(page, "label", "test"));
        Assert.Null(LibraryProfiles.UniqueExactId(page with { Pagination = new(1, 2, 100, 120) }, "label", "Test"));
    }

    [Fact]
    public void SimilarNamesAndNumberedHomonymsCannotEstablishIdentity()
    {
        var page = new DiscogsPage<DiscogsSearchResult>(new(1, 1, 100, 2),
            [new(7, "artist", "Origin"), new(8, "artist", "Origin (2)")]);
        Assert.Null(LibraryProfiles.UniqueExactId(page, "artist", "Origin"));
        Assert.Null(LibraryProfiles.UniqueExactId(page, "label", "Origin"));
    }
}
