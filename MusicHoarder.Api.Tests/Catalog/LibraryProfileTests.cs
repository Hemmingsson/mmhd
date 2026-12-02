using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using MusicHoarder.Api.Tests.Persistence;
using MusicHoarder.Api.Tests.Auth;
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
    public void FallbackFillsMissingFieldsWithoutReplacingDiscogsMetadata()
    {
        var primary = new LibraryProfile("Artist", "Discogs bio", null, "Real name", null, null,
            [], [new("Discogs group", "https://www.discogs.com/artist/1")], ["Existing"], [], null);
        var fallback = new MusicHoarder.Api.Enrichment.MusicBrainzArtistProfile(
            "https://musicbrainz.org/artist/test", "Other bio", "SE", ["Existing", "Alias"],
            ["javascript:alert(1)", "https://example.org"], [new("Member", "https://musicbrainz.org/artist/member", true)]);
        LibraryProfile Merge(LibraryProfile input)
        {
            var observation = new MusicHoarder.Api.Catalog.Selection.MusicBrainzObservation<MusicHoarder.Api.Enrichment.MusicBrainzArtistProfile>(fallback,
                new("musicbrainz", "v1", "only-source"));
            return MusicHoarder.Api.Catalog.Selection.ProfileSelection.Apply(LibraryProfiles.MergeLists(input, observation),
                MusicHoarder.Api.Catalog.Selection.ProfileSelection.Discogs(input)
                    .Concat(MusicHoarder.Api.Catalog.Selection.ProfileSelection.MusicBrainz(observation)));
        }
        var merged = Merge(primary);
        Assert.Equal("Discogs bio", merged.Profile);
        Assert.Equal("Real name", merged.RealName);
        Assert.Equal("SE", merged.Country);
        Assert.Equal(2, merged.Variations.Count);
        Assert.Equal("Discogs group", Assert.Single(merged.Groups).Name);
        Assert.Equal("Member", Assert.Single(merged.Members!).Name);
        Assert.DoesNotContain(merged.Links, l => l.StartsWith("javascript:"));
        Assert.Equal("Other bio", Merge(primary with { Profile = " " }).Profile);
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
            AssertSelection(profile, "image", "deezer", "only-source");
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
    public async Task ArtistWithoutRawSnapshotKeepsKnownIdAndStoredFieldsWhenProviderIsOffline()
    {
        await using var db = CatalogTestKit.NewContext(CatalogTestKit.OwnerA);
        var graph = CatalogTestKit.SeedDiscogsOnlyRelease(db);
        CatalogTestKit.AddOwnedSong(db, CatalogTestKit.OwnerA, graph.Release, "Track", graph.Artist.DiscogsId);
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var ingestor = new CatalogIngestor(db, TimeProvider.System, CatalogIngestionTestKit.Monitor(CatalogIngestionTestKit.Options()));
        await ingestor.MarkUnavailableAsync(MusicHoarder.Api.Persistence.CatalogEntityKind.Artist, graph.Artist.DiscogsId, "timeout");
        var response = await LibraryProfiles.GetAsync("artist", graph.Artist.Name, db, new CatalogQueryService(db),
            ingestor, new FakeDiscogsClient(), new FakeMusicBrainz(), cache, default);
        var profile = Assert.IsType<LibraryProfile>(((IValueHttpResult)response).Value);
        Assert.Equal(graph.Artist.Id, profile.CatalogId);
        Assert.Equal("Berlin duo", profile.Profile);
        Assert.True(profile.Selection!["profile"].Stale);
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
        db.ArtistCatalogLinks.Add(new() { ArtistKey = MusicHoarder.Api.Matching.TitleNormalizer.NormalizeForSearch(graph.Artist.Name),
            Status = MusicHoarder.Api.Persistence.ArtistCatalogLinkStatus.Chosen, DeezerArtistId = "123", PictureUrl = "https://example.org/other.jpg" });
        await db.SaveChangesAsync();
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
        Assert.Equal("https://example.org/artist.jpg", profile.Image);
        AssertSelection(profile, "image", "discogs", "field-preference");
        Assert.Equal(graph.Artist.Id, profile.CatalogId);
        Assert.Equal("Berlin duo", profile.Profile);
        Assert.Equal("Member", Assert.Single(profile.Members!).Name);
        Assert.Equal(2, profile.Images!.Count);
        Assert.Equal("https://example.org/thumb.jpg", profile.Images[1].Url);
    }

    [Fact]
    public async Task MusicBrainzProfileSurvivesFailedRefreshWithItsOriginalVersion()
    {
        await using var db = CatalogTestKit.NewContext();
        db.ArtistCatalogLinks.Add(new() { ArtistKey = MusicHoarder.Api.Matching.TitleNormalizer.NormalizeForSearch("Artist"),
            Status = MusicHoarder.Api.Persistence.ArtistCatalogLinkStatus.Linked, DeezerArtistId = "123" });
        await db.SaveChangesAsync();
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var transport = new ProfileTransport();
        using var http = new HttpClient(transport) { BaseAddress = new("https://example.test/") };
        var mb = new MusicHoarder.Api.Enrichment.MusicBrainzWebService(http,
            Microsoft.Extensions.Options.Options.Create(new MusicHoarder.Api.Options.MusicEnricherOptions {
                SourceDirectory = "/src", DestinationDirectory = "/dest", MusicBrainzRequestsPerSecond = 10 }),
            Microsoft.Extensions.Logging.Abstractions.NullLogger<MusicHoarder.Api.Enrichment.MusicBrainzWebService>.Instance);
        async Task<LibraryProfile> Read()
        {
            var result = await LibraryProfiles.GetAsync("artist", "Artist", db, new CatalogQueryService(db),
                new CatalogIngestor(db, TimeProvider.System, CatalogIngestionTestKit.Monitor(CatalogIngestionTestKit.Options())),
                new FakeDiscogsClient(), mb, cache, default);
            return Assert.IsType<LibraryProfile>(((IValueHttpResult)result).Value);
        }
        var first = await Read();
        AssertSelection(first, "profile", "musicbrainz", "only-source");
        cache.Remove("artist-profile-mb:https://www.deezer.com/artist/123");
        transport.Fail = true;
        var second = await Read();
        Assert.Equal(first.Profile, second.Profile);
        Assert.Equal(first.Selection!["profile"].EvidenceVersion, second.Selection!["profile"].EvidenceVersion);
        Assert.True(second.Selection["profile"].Stale);
        AssertSelection(second, "variations", "musicbrainz", "only-source");
    }

    private sealed class ProfileTransport : HttpMessageHandler
    {
        internal bool Fail { get; set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var body = request.RequestUri!.AbsolutePath.Contains("/artist/", StringComparison.Ordinal)
                ? """{"annotation":"Biography","country":"SE","aliases":[{"name":"Alias"}]}"""
                : """{"relations":[{"artist":{"id":"11111111-1111-1111-1111-111111111111"}}]}""";
            return Task.FromResult(new HttpResponseMessage(Fail ? System.Net.HttpStatusCode.BadGateway : System.Net.HttpStatusCode.OK)
                { Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json") });
        }
    }

    [PostgresFact]
    public async Task LockedValueSurvivesRefresh()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        await using var db = database.NewContext();
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var ingestor = new CatalogIngestor(db, TimeProvider.System,
            CatalogIngestionTestKit.Monitor(CatalogIngestionTestKit.Options()));
        var document = new DiscogsLabel(123, "Studio", Profile: "Based in Sweden.");
        var label = await ingestor.UpsertLabelAsync(new(document,
            System.Text.Json.JsonSerializer.Serialize(document, DiscogsJson.Options)));
        // Schema supplied by the follow-on migration. The reader must also work before it lands.
        async Task<LibraryProfile> Read(MusicHoarder.Api.Auth.CurrentUser user)
        {
            var response = await LibraryProfiles.GetResolvedAsync("label", document.Name, db,
                new CatalogQueryService(db), ingestor, new FakeDiscogsClient(), new FakeMusicBrainz(),
                cache, null!, new TestCurrentUserAccessor(user), default);
            return Assert.IsType<LibraryProfile>(((IValueHttpResult)response).Value);
        }
        Assert.Equal(document.Profile, (await Read(TestCurrentUserAccessor.OwnerUser)).Profile);
        await db.Database.ExecuteSqlRawAsync(Selection.ProfileHttpTests.ProfileLockFixture);
        var writer = new TestCurrentUserAccessor(TestCurrentUserAccessor.OwnerUser);
        var written = await MusicHoarder.Api.Catalog.Selection.ProfileLocks.SetAsync("label", label.Id,
            "profile", new("Private notes"), writer, db, default);
        Assert.Equal(204, ((IStatusCodeHttpResult)written).StatusCode);
        await ingestor.MarkUnavailableAsync(MusicHoarder.Api.Persistence.CatalogEntityKind.Label, document.Id, "upstream timeout");
        var owner = await Read(TestCurrentUserAccessor.OwnerUser);
        Assert.Equal("Private notes", owner.Profile);
        AssertSelection(owner, "profile", "owner", "manual-lock");
        var other = await Read(TestCurrentUserAccessor.FriendUser);
        Assert.Equal(document.Profile, other.Profile);
        AssertSelection(other, "profile", "discogs", "only-source");
        Assert.True(other.Selection!["profile"].Stale);
        Assert.Equal(other.Selection["profile"], owner.Selection!["profile"].Underlying);
        await MusicHoarder.Api.Catalog.Selection.ProfileLocks.RemoveAsync("label", label.Id, "profile", writer, db, default);
        Assert.Equal(document.Profile, (await Read(TestCurrentUserAccessor.OwnerUser)).Profile);
    }

    private static void AssertSelection(LibraryProfile profile, string field, string source, string reason)
    {
        var json = System.Text.Json.JsonSerializer.SerializeToElement(profile, System.Text.Json.JsonSerializerOptions.Web);
        var evidence = json.GetProperty("selection").GetProperty(field);
        Assert.Equal(source, evidence.GetProperty("source").GetString());
        Assert.Equal(reason, evidence.GetProperty("reason").GetString());
        Assert.False(string.IsNullOrWhiteSpace(evidence.GetProperty("evidenceVersion").GetString()));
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
