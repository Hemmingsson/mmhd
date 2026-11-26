using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.Options;
using MusicHoarder.Api.Catalog.Joint;
using MusicHoarder.Api.Deezer;
using MusicHoarder.Api.Endpoints;
using MusicHoarder.Api.Jobs;
using MusicHoarder.Api.Options;
using MusicHoarder.Api.Persistence;
using MusicHoarder.Api.Spotify;
using MusicHoarder.Api.Tests.Artists;
using MusicHoarder.Api.Tests.Auth;
using MusicHoarder.Api.Tests.Deezer;

namespace MusicHoarder.Api.Tests.Catalog.Joint;

public class CatalogJointArtistTests
{
    private static readonly MusicEnricherOptions Enabled = ArtistTestKit.EnricherOptions();

    private static CatalogJointArtistService Service(
        MusicHoarderDbContext db, FakeDeezerCatalogService deezer, StubSpotify spotify,
        MusicEnricherOptions? opts = null, bool credentials = true) =>
        new(db, deezer, spotify, new StubCredentials(credentials ? ("id", "secret") : (null, null)),
            Microsoft.Extensions.Options.Options.Create(opts ?? Enabled));

    private static FakeDeezerCatalogService DeezerWith(string artist = "Daft Punk")
    {
        var deezer = new FakeDeezerCatalogService();
        deezer.ArtistSearchResults.Add(new DeezerArtistCandidate(artist, null, "27", 1000, 3));
        deezer.ArtistReleases["27"] = [ArtistTestKit.Release("a1", "Discovery"), ArtistTestKit.Release("a2", "Homework", date: "1997-01-20")];
        return deezer;
    }

    private static StubSpotify SpotifyWith(string artist = "Daft Punk") => new()
    {
        Albums = [new SpotifyArtistAlbum("s1", "Discovery", [artist], "album", "2001-03-12", "https://i/s1.jpg"),
                  new SpotifyArtistAlbum("s2", "Random Access Memories", [artist], "album", "2013-05-17", null)],
    };

    [Fact]
    public async Task SpotifyAndDeezerSectionsListTheArtistsReleasesWithOwnership()
    {
        await using var db = ArtistTestKit.NewContext();
        db.Songs.Add(ArtistTestKit.Song("One More Time", "Discovery"));
        await db.SaveChangesAsync();
        var service = Service(db, DeezerWith(), SpotifyWith());

        var deezer = await service.BuildAsync(JointSources.Deezer, "Daft Punk", default);
        var spotify = await service.BuildAsync(JointSources.Spotify, "Daft Punk", default);

        Assert.Equal("ok", deezer.Status);
        Assert.Equal("27", deezer.MatchedId);
        Assert.Equal(["Discovery", "Homework"], deezer.Releases.OrderByDescending(r => r.Year).Select(r => r.Title));
        Assert.True(deezer.Releases.Single(r => r.Title == "Discovery").Owned);
        Assert.False(deezer.Releases.Single(r => r.Title == "Homework").Owned);
        Assert.Equal("ok", spotify.Status);
        Assert.Equal("Random Access Memories", spotify.Releases[0].Title);
        Assert.True(spotify.Releases.Single(r => r.Title == "Discovery").Owned);
        Assert.Equal(["s2"], spotify.Releases[0].EditionIds);
    }

    [Fact]
    public async Task OneProviderFailingLeavesTheOtherSectionsIntact()
    {
        await using var db = ArtistTestKit.NewContext();
        var deezer = DeezerWith();
        deezer.ArtistSearchError = new HttpRequestException("deezer is down");
        var service = Service(db, deezer, SpotifyWith());

        var failed = await service.BuildAsync(JointSources.Deezer, "Daft Punk", default);
        var spotify = await service.BuildAsync(JointSources.Spotify, "Daft Punk", default);

        Assert.Equal("failed", failed.Status);
        Assert.Empty(failed.Releases);
        Assert.Equal("ok", spotify.Status);
        Assert.Equal(2, spotify.Releases.Count);
    }

    [Fact]
    public async Task ASearchHitForAnotherArtistIsNotShownAsTheirs()
    {
        await using var db = ArtistTestKit.NewContext();
        var service = Service(db, DeezerWith("Daft Punk Tribute Orchestra"), SpotifyWith("Someone Else"));

        Assert.Equal("unmatched", (await service.BuildAsync(JointSources.Deezer, "Daft Punk", default)).Status);
        Assert.Equal("unmatched", (await service.BuildAsync(JointSources.Spotify, "Daft Punk", default)).Status);
    }

    [Fact]
    public async Task DisabledSourcesAreReportedSoThePageCanHideThem()
    {
        await using var db = ArtistTestKit.NewContext();
        var off = ArtistTestKit.EnricherOptions(o => o.EnableDeezerProvider = false);

        Assert.Equal("disabled", (await Service(db, DeezerWith(), SpotifyWith(), off).BuildAsync(JointSources.Deezer, "Daft Punk", default)).Status);
        Assert.Equal("disabled", (await Service(db, DeezerWith(), SpotifyWith(), credentials: false).BuildAsync(JointSources.Spotify, "Daft Punk", default)).Status);
    }

    [Fact]
    public async Task EndpointRejectsAnUnknownSourceAndAnEmptyName()
    {
        await using var db = ArtistTestKit.NewContext();
        var service = Service(db, DeezerWith(), SpotifyWith());

        Assert.Equal(400, ((IStatusCodeHttpResult)await CatalogEndpoints.GetJointArtistSection("discogs", "x", service, default)).StatusCode);
        Assert.Equal(400, ((IStatusCodeHttpResult)await CatalogEndpoints.GetJointArtistSection("spotify", " ", service, default)).StatusCode);
        Assert.IsAssignableFrom<IValueHttpResult>(await CatalogEndpoints.GetJointArtistSection("spotify", "Daft Punk", service, default));
    }

    [Fact]
    public async Task SpotifyReturningNullOrRateLimitLeavesDeezerIntact()
    {
        await using var db = ArtistTestKit.NewContext();
        var spotifyNull = new StubSpotify { Albums = null };
        var serviceNull = Service(db, DeezerWith(), spotifyNull);

        var failed = await serviceNull.BuildAsync(JointSources.Spotify, "Daft Punk", default);
        var deezer = await serviceNull.BuildAsync(JointSources.Deezer, "Daft Punk", default);

        Assert.Equal("failed", failed.Status);
        Assert.Empty(failed.Releases);
        Assert.Equal("ok", deezer.Status);
        Assert.Equal(2, deezer.Releases.Count);

        var spotifyRateLimited = new StubSpotify { SearchError = new MusicHoarder.Api.Enrichment.ProviderRateLimitedException(TimeSpan.FromSeconds(30)) };
        var rateLimited = await Service(db, DeezerWith(), spotifyRateLimited).BuildAsync(JointSources.Spotify, "Daft Punk", default);
        Assert.Equal("failed", rateLimited.Status);
    }

    [Fact]
    public async Task DiscogsDisambiguatorSuffixStillMatchesProviders()
    {
        await using var db = ArtistTestKit.NewContext();
        var service = Service(db, DeezerWith("Daft Punk"), SpotifyWith("Daft Punk"));

        var deezer = await service.BuildAsync(JointSources.Deezer, "Daft Punk (2)", default);
        var spotify = await service.BuildAsync(JointSources.Spotify, "Daft Punk (2)", default);

        Assert.Equal("ok", deezer.Status);
        Assert.Equal("ok", spotify.Status);
        Assert.Equal(2, deezer.Releases.Count);
        Assert.Equal(2, spotify.Releases.Count);
    }

    [Fact]
    public async Task SpotifyEditionGroupingPrefersDatedEditionAndFallsBackForCoverArt()
    {
        await using var db = ArtistTestKit.NewContext();
        var spotify = new StubSpotify
        {
            Albums =
            [
                new SpotifyArtistAlbum("s-nodate", "Discovery (Deluxe)", ["Daft Punk"], "album", null, "https://i/deluxe.jpg"),
                new SpotifyArtistAlbum("s-dated", "Discovery", ["Daft Punk"], "album", "2001-03-12", null),
            ],
        };

        var section = await Service(db, new FakeDeezerCatalogService(), spotify).BuildAsync(JointSources.Spotify, "Daft Punk", default);

        var release = Assert.Single(section.Releases);
        Assert.Equal("Discovery", release.Title);
        Assert.Equal(2001, release.Year);
        Assert.Equal("https://i/deluxe.jpg", release.CoverUrl);
        Assert.Equal(["s-dated", "s-nodate"], release.EditionIds);
    }

    [Fact]
    public async Task GetOnASpotifyAlbumQueuesItsTracksInApp()
    {
        var user = new TestCurrentUserAccessor(TestCurrentUserAccessor.OwnerUser);
        await using var db = ArtistTestKit.NewContext();
        var spotify = SpotifyWith();
        spotify.Details["s2"] = new SpotifyAlbumDetail("s2", "Random Access Memories", "Daft Punk", 2013, null,
            [new(1, 1, "Give Life Back to Music", 274000, "t1"), new(1, 2, "The Game of Love", 321000, "t2")]);
        var queuer = ArtistTestKit.Queuer(db, new FakeDeezerCatalogService());
        var jobs = new JobManager();

        var result = await CatalogEndpoints.QueueSpotifyAlbum(
            new("Daft Punk", ["s2"], "album"), spotify, new StubCredentials(("id", "secret")), queuer, user, jobs,
            Microsoft.Extensions.Options.Options.Create(Enabled), default);

        var json = System.Text.Json.JsonSerializer.SerializeToElement(((IValueHttpResult)result).Value);
        Assert.Equal(2, json.GetProperty("queued").GetInt32());
        Assert.True(json.GetProperty("jobStarted").GetBoolean());
        Assert.Equal(2, db.WishlistItems.Count(w => w.Album == "Random Access Memories"));
    }

    [Fact]
    public async Task QueueSpotifyAlbumGuardsDisabledAndOutagePaths()
    {
        var user = new TestCurrentUserAccessor(TestCurrentUserAccessor.OwnerUser);
        await using var db = ArtistTestKit.NewContext();
        var queuer = ArtistTestKit.Queuer(db, new FakeDeezerCatalogService());
        var jobs = new JobManager();
        var creds = new StubCredentials(("id", "secret"));

        var downloadsOff = ArtistTestKit.EnricherOptions(o => o.EnableWishlistDownloads = false);
        Assert.Equal(409, ((IStatusCodeHttpResult)await CatalogEndpoints.QueueSpotifyAlbum(
            new("Daft Punk", ["s2"], "album"), SpotifyWith(), creds, queuer, user, jobs,
            Microsoft.Extensions.Options.Options.Create(downloadsOff), default)).StatusCode);

        var spotifyOff = ArtistTestKit.EnricherOptions(o => o.EnableSpotifyApiProvider = false);
        Assert.Equal(409, ((IStatusCodeHttpResult)await CatalogEndpoints.QueueSpotifyAlbum(
            new("Daft Punk", ["s2"], "album"), SpotifyWith(), creds, queuer, user, jobs,
            Microsoft.Extensions.Options.Options.Create(spotifyOff), default)).StatusCode);

        var failingSpotify = new StubSpotify { DetailError = new HttpRequestException("spotify down") };
        Assert.Equal(503, ((IStatusCodeHttpResult)await CatalogEndpoints.QueueSpotifyAlbum(
            new("Daft Punk", ["s2"], "album"), failingSpotify, creds, queuer, user, jobs,
            Microsoft.Extensions.Options.Options.Create(Enabled), default)).StatusCode);
    }

    private sealed class StubCredentials((string? Id, string? Secret) pair) : ISpotifyAppCredentialsProvider
    {
        public Task<(string? ClientId, string? ClientSecret)> ResolveAsync(CancellationToken ct = default) =>
            Task.FromResult((pair.Id, pair.Secret));
    }

    private sealed class StubSpotify : ISpotifyCatalogSearchService
    {
        public IReadOnlyList<SpotifyArtistAlbum>? Albums { get; set; } = [];
        public Exception? SearchError { get; set; }
        public Exception? DetailError { get; set; }
        public Dictionary<string, SpotifyAlbumDetail> Details { get; } = new();

        public Task<IReadOnlyList<SpotifyArtistAlbum>?> SearchArtistAlbumsAsync(string clientId, string clientSecret, string artist, CancellationToken ct = default) =>
            SearchError is { } error
                ? Task.FromException<IReadOnlyList<SpotifyArtistAlbum>?>(error)
                : Task.FromResult(Albums);

        public Task<SpotifyAlbumDetail?> GetAlbumAsync(string clientId, string clientSecret, string albumId, CancellationToken ct = default) =>
            DetailError is { } error
                ? Task.FromException<SpotifyAlbumDetail?>(error)
                : Task.FromResult(Details.GetValueOrDefault(albumId));

        public Task<IReadOnlyList<SpotifyCatalogTrack>> SearchTracksAsync(string clientId, string clientSecret, string query, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<SpotifyCatalogTrack>>([]);
        public Task<SpotifyCatalogTrack?> GetTrackAsync(string clientId, string clientSecret, string trackId, CancellationToken ct = default) =>
            Task.FromResult<SpotifyCatalogTrack?>(null);
        public Task<string?> GetTrackAlbumIdAsync(string clientId, string clientSecret, string trackId, CancellationToken ct = default) =>
            Task.FromResult<string?>(null);
        public Task<string?> SearchAlbumIdAsync(string clientId, string clientSecret, string artist, string album, CancellationToken ct = default) =>
            Task.FromResult<string?>(null);
        public Task<IReadOnlyList<SpotifyAlbumCandidate>> SearchAlbumCandidatesAsync(string clientId, string clientSecret, string artist, string album, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<SpotifyAlbumCandidate>>([]);
        public Task<IReadOnlyList<SpotifyArtistCandidate>> SearchArtistCandidatesAsync(string clientId, string clientSecret, string name, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<SpotifyArtistCandidate>>([]);
        public Task<string?> SearchTrackIdByIsrcAsync(string clientId, string clientSecret, string isrc, CancellationToken ct = default) =>
            Task.FromResult<string?>(null);
    }
}
