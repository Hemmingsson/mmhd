using System.Net;
using System.Text;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using MusicHoarder.Api.Options;
using MusicHoarder.Api.Spotify;

namespace MusicHoarder.Api.Tests.Spotify;

public class SpotifyCatalogSearchServiceTests
{
    [Fact]
    public async Task SearchTracksAsync_ParsesTrack_IncludingIsrcAlbumYear()
    {
        var handler = new FakeHttpHandler();
        handler.EnqueueJsonResponse("""{"access_token":"tok","token_type":"Bearer","expires_in":3600}""");
        handler.EnqueueJsonResponse(
            """
            {
              "tracks": {
                "items": [
                  {
                    "id": "track1",
                    "name": "Song Name",
                    "duration_ms": 200000,
                    "track_number": 4,
                    "explicit": true,
                    "artists": [{"name": "Artist One"}, {"name": "Artist Two"}],
                    "album": {
                      "name": "Album A",
                      "release_date": "2019-03-15"
                    },
                    "external_ids": { "isrc": "USRC17607839" }
                  }
                ]
              }
            }
            """);

        var service = CreateService(handler);
        var tracks = await service.SearchTracksAsync("cid", "sec", "artist song", CancellationToken.None);

        Assert.Single(tracks);
        var t = tracks[0];
        Assert.Equal("track1", t.Id);
        Assert.Equal("Song Name", t.Title);
        Assert.Equal("Artist One, Artist Two", t.Artist);
        Assert.Equal("Album A", t.AlbumName);
        Assert.Equal(2019, t.ReleaseYear);
        Assert.Equal(4, t.TrackNumber);
        Assert.Equal(200000, t.DurationMs);
        Assert.Equal("USRC17607839", t.Isrc);
        Assert.True(t.Explicit);
        Assert.Equal(2, handler.SendCount);
    }

    [Fact]
    public async Task SearchTracksAsync_SecondCallSameQuery_UsesSearchCache_SkipsHttp()
    {
        var handler = new FakeHttpHandler();
        handler.EnqueueJsonResponse("""{"access_token":"tok","token_type":"Bearer","expires_in":3600}""");
        handler.EnqueueJsonResponse("""{"tracks":{"items":[{"id":"a","name":"N","duration_ms":1,"artists":[{"name":"X"}],"album":{"name":"Al","release_date":"2020"}}]}}""");

        using var cache = new MemoryCache(new MemoryCacheOptions());
        var service = CreateService(handler, cache);

        _ = await service.SearchTracksAsync("cid", "sec", "same query", CancellationToken.None);
        var firstCount = handler.SendCount;

        _ = await service.SearchTracksAsync("cid", "sec", "same query", CancellationToken.None);

        Assert.Equal(firstCount, handler.SendCount);
    }

    [Fact]
    public async Task SearchTracksAsync_DifferentQuery_AfterCache_StillUsesTokenCache_OneHttpCall()
    {
        var handler = new FakeHttpHandler();
        handler.EnqueueJsonResponse("""{"access_token":"tok","token_type":"Bearer","expires_in":3600}""");
        handler.EnqueueJsonResponse("""{"tracks":{"items":[{"id":"a","name":"N","duration_ms":1,"artists":[{"name":"X"}],"album":{"name":"Al","release_date":"2020"}}]}}""");
        handler.EnqueueJsonResponse("""{"tracks":{"items":[{"id":"b","name":"M","duration_ms":2,"artists":[{"name":"Y"}],"album":{"name":"Bl","release_date":"2021"}}]}}""");

        using var cache = new MemoryCache(new MemoryCacheOptions());
        var service = CreateService(handler, cache);

        _ = await service.SearchTracksAsync("cid", "sec", "query one", CancellationToken.None);
        Assert.Equal(2, handler.SendCount);

        _ = await service.SearchTracksAsync("cid", "sec", "query two", CancellationToken.None);
        Assert.Equal(3, handler.SendCount);
    }

    [Fact]
    public async Task SearchTracksAsync_EmptyCredentials_ReturnsEmpty()
    {
        var handler = new FakeHttpHandler();
        var service = CreateService(handler);
        var tracks = await service.SearchTracksAsync("", "", "q", CancellationToken.None);
        Assert.Empty(tracks);
        Assert.Equal(0, handler.SendCount);
    }

    [Fact]
    public async Task GetAlbumAsync_ParsesTracklistWithDiscAndTrackNumbers()
    {
        var handler = new FakeHttpHandler();
        handler.EnqueueJsonResponse("""{"access_token":"tok","token_type":"Bearer","expires_in":3600}""");
        handler.EnqueueJsonResponse(
            """
            {
              "id": "alb-1",
              "name": "Discovery",
              "release_date": "2001-03-12",
              "artists": [{"name": "Daft Punk"}],
              "images": [{"url": "https://img/cover.jpg"}],
              "tracks": {
                "items": [
                  {"id": "t1", "name": "One More Time", "disc_number": 1, "track_number": 1, "duration_ms": 320000},
                  {"id": "t2", "name": "Aerodynamic", "disc_number": 1, "track_number": 2, "duration_ms": 210000}
                ]
              }
            }
            """);

        var album = await CreateService(handler).GetAlbumAsync("cid", "sec", "alb-1", CancellationToken.None);

        Assert.NotNull(album);
        Assert.Equal("alb-1", album!.Id);
        Assert.Equal("Discovery", album.Name);
        Assert.Equal("Daft Punk", album.Artist);
        Assert.Equal(2001, album.Year);
        Assert.Equal("https://img/cover.jpg", album.ImageUrl);
        Assert.Equal(2, album.Tracks.Count);
        Assert.Equal((1, 1, "One More Time", 320000, "t1"),
            (album.Tracks[0].DiscNumber, album.Tracks[0].TrackNumber, album.Tracks[0].Title, album.Tracks[0].DurationMs, album.Tracks[0].Id));
    }

    [Fact]
    public async Task SearchArtistsAsync_ReturnsNullOnFailureOrMalformedJsonWithoutCaching_AndCachesSuccess()
    {
        var handler = new FakeHttpHandler();
        handler.EnqueueJsonResponse("""{"access_token":"tok","token_type":"Bearer","expires_in":3600}""");
        handler.EnqueueStatus(HttpStatusCode.ServiceUnavailable);
        handler.EnqueueJsonResponse("not valid json");
        handler.EnqueueJsonResponse(
            """{"artists":{"items":[{"id":"sp1","name":"Daft Punk","followers":{"total":500},"images":[{"url":"https://i/a.jpg"}]}]}}""");

        using var cache = new MemoryCache(new MemoryCacheOptions());
        var service = CreateService(handler, cache);

        Assert.Null(await service.SearchArtistsAsync("cid", "sec", "Daft Punk", CancellationToken.None));
        Assert.Null(await service.SearchArtistsAsync("cid", "sec", "Daft Punk", CancellationToken.None));

        var recovered = await service.SearchArtistsAsync("cid", "sec", "Daft Punk", CancellationToken.None);
        Assert.NotNull(recovered);
        var hit = Assert.Single(recovered!);
        Assert.Equal("sp1", hit.Id);
        Assert.Equal("Daft Punk", hit.Name);
        Assert.Equal(500, hit.Followers);
        Assert.Contains("/v1/search?q=Daft%20Punk&type=artist&limit=10", handler.RequestUris.Last());

        var countAfterRecovery = handler.SendCount;
        var cached = await service.SearchArtistsAsync("cid", "sec", "Daft Punk", CancellationToken.None);
        Assert.NotNull(cached);
        Assert.Equal(countAfterRecovery, handler.SendCount);
    }

    [Fact]
    public async Task GetArtistAlbumsAsync_PagesThroughNextUpToCap_AndCachesCompleteResult()
    {
        var handler = new FakeHttpHandler();
        handler.EnqueueJsonResponse("""{"access_token":"tok","token_type":"Bearer","expires_in":3600}""");
        handler.EnqueueJsonResponse(
            """{"items":[{"id":"s1","name":"Homework","album_type":"album","release_date":"1997-01-20","artists":[{"name":"Daft Punk"}]}],"next":"https://api.spotify.com/v1/artists/sp1/albums?include_groups=album,single,compilation&limit=50&offset=50"}""");
        handler.EnqueueJsonResponse(
            """{"items":[{"id":"s2","name":"Discovery","album_type":"album","release_date":"2001-03-12","artists":[{"name":"Daft Punk"}]}],"next":null}""");

        using var cache = new MemoryCache(new MemoryCacheOptions());
        var service = CreateService(handler, cache);

        var albums = await service.GetArtistAlbumsAsync("cid", "sec", "sp1", CancellationToken.None);
        Assert.NotNull(albums);
        Assert.Equal(["Homework", "Discovery"], albums!.Select(a => a.Name));
        Assert.Contains("/v1/artists/sp1/albums?include_groups=album,single,compilation&limit=50", handler.RequestUris[1]);
        Assert.Contains("offset=50", handler.RequestUris[2]);

        var countAfterFirst = handler.SendCount;
        var cached = await service.GetArtistAlbumsAsync("cid", "sec", "sp1", CancellationToken.None);
        Assert.NotNull(cached);
        Assert.Equal(2, cached!.Count);
        Assert.Equal(countAfterFirst, handler.SendCount);
    }

    [Fact]
    public async Task GetArtistAlbumsAsync_CapsAtFourPages_AndReturnsNullWithoutCachingOnMidRunFailure()
    {
        var failHandler = new FakeHttpHandler();
        failHandler.EnqueueJsonResponse("""{"access_token":"tok","token_type":"Bearer","expires_in":3600}""");
        failHandler.EnqueueJsonResponse(
            """{"items":[{"id":"s1","name":"Page 1","album_type":"album","release_date":"2001","artists":[{"name":"A"}]}],"next":"https://api.spotify.com/v1/artists/sp1/albums?offset=50&limit=50"}""");
        failHandler.EnqueueStatus(HttpStatusCode.BadGateway);
        failHandler.EnqueueJsonResponse(
            """{"items":[{"id":"s2","name":"Recovered","album_type":"album","release_date":"2001","artists":[{"name":"A"}]}],"next":null}""");

        using var failCache = new MemoryCache(new MemoryCacheOptions());
        var failService = CreateService(failHandler, failCache);
        Assert.Null(await failService.GetArtistAlbumsAsync("cid", "sec", "sp1", CancellationToken.None));
        var recovered = await failService.GetArtistAlbumsAsync("cid", "sec", "sp1", CancellationToken.None);
        Assert.NotNull(recovered);
        Assert.Equal(new[] { "Page 1", "Recovered" }, recovered.Select(x => x.Name));
        // The successful first page is reused, while the failed page is fetched again.
        Assert.Equal(4, failHandler.SendCount); // token, page 1, failed page 2, recovered page 2
        Assert.Equal(recovered, await failService.GetArtistAlbumsAsync("cid", "sec", "sp1", CancellationToken.None));
        Assert.Equal(4, failHandler.SendCount);

        var capHandler = new FakeHttpHandler();
        capHandler.EnqueueJsonResponse("""{"access_token":"tok","token_type":"Bearer","expires_in":3600}""");
        for (var i = 1; i <= 5; i++)
        {
            capHandler.EnqueueJsonResponse(
                $$"""{"items":[{"id":"s{{i}}","name":"Album {{i}}","album_type":"album","release_date":"200{{i}}","artists":[{"name":"A"}]}],"next":"https://api.spotify.com/v1/artists/sp2/albums?offset={{i * 50}}&limit=50"}""");
        }

        var capped = await CreateService(capHandler).GetArtistAlbumsAsync("cid", "sec", "sp2", CancellationToken.None);
        Assert.NotNull(capped);
        Assert.Equal(4, capped!.Count);
        Assert.Equal(5, capHandler.SendCount); // 1 token + 4 pages
    }

    private static SpotifyCatalogSearchService CreateService(FakeHttpHandler handler, IMemoryCache? cache = null)
    {
        cache ??= new MemoryCache(new MemoryCacheOptions());
        var httpClient = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(30) };
        var opts = Microsoft.Extensions.Options.Options.Create(new MusicEnricherOptions
        {
            SourceDirectory = "/s",
            DestinationDirectory = "/d",
            SpotifyApiRequestsPerSecond = 20,
            SpotifyApiSearchLimit = 10,
            SpotifyApiSearchCacheMinutes = 60
        });
        var api = new SpotifyClientCredentialsClient(httpClient, cache, opts, NullLogger<SpotifyClientCredentialsClient>.Instance, TimeProvider.System);
        return new SpotifyCatalogSearchService(api, cache, opts);
    }

    private sealed class FakeHttpHandler : HttpMessageHandler
    {
        private readonly Queue<HttpResponseMessage> _responses = new();

        public int SendCount { get; private set; }
        public List<string> RequestUris { get; } = [];

        public void EnqueueJsonResponse(string json)
        {
            _responses.Enqueue(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json")
            });
        }

        public void EnqueueStatus(HttpStatusCode status)
        {
            _responses.Enqueue(new HttpResponseMessage(status)
            {
                Content = new StringContent("", Encoding.UTF8, "application/json")
            });
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            SendCount++;
            RequestUris.Add(request.RequestUri?.AbsoluteUri ?? "");
            return Task.FromResult(_responses.Dequeue());
        }
    }
}
