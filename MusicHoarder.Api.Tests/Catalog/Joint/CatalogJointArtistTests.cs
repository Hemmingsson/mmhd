using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using MusicHoarder.Api.Catalog;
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
        MusicHoarderDbContext db, IDeezerCatalogService deezer, ISpotifyCatalogSearchService spotify,
        MusicEnricherOptions? opts = null, bool credentials = true, TimeSpan? timeout = null) =>
        new(db, deezer, spotify, new StubCredentials(credentials ? ("id", "secret") : (null, null)),
            Microsoft.Extensions.Options.Options.Create(opts ?? Enabled))
        {
            SourceTimeout = timeout ?? TimeSpan.FromSeconds(25),
        };

    private static FakeDeezerCatalogService DeezerWith(string artist = "Daft Punk", string id = "27")
    {
        var deezer = new FakeDeezerCatalogService();
        deezer.ArtistSearchResults.Add(new DeezerArtistCandidate(artist, null, id, 1000, 3));
        deezer.ArtistReleases[id] = [ArtistTestKit.Release("a1", "Discovery"), ArtistTestKit.Release("a2", "Homework", date: "1997-01-20")];
        return deezer;
    }

    private static StubSpotify SpotifyWith(string artist = "Daft Punk", string id = "sp-daft") => new()
    {
        Artists = [new SpotifyArtistSearchHit(id, artist, 1000, null)],
        AlbumsByArtist =
        {
            [id] =
            [
                new SpotifyArtistAlbum("s1", "Discovery", [artist], "album", "2001-03-12", "https://i/s1.jpg"),
                new SpotifyArtistAlbum("s2", "Random Access Memories", [artist], "album", "2013-05-17", null),
            ],
        },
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
        Assert.Equal("sp-daft", spotify.MatchedId);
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
    public async Task ParentheticalQualifierInNameDoesNotMatchUnqualifiedArtist()
    {
        await using var db = ArtistTestKit.NewContext();
        var deezer = DeezerWith("Nirvana", "dz-us");
        var spotify = SpotifyWith("Nirvana", "sp-us");
        var service = Service(db, deezer, spotify);

        Assert.Equal("unmatched", (await service.BuildAsync(JointSources.Deezer, "Nirvana (UK)", default)).Status);
        Assert.Equal("unmatched", (await service.BuildAsync(JointSources.Spotify, "Nirvana (UK)", default)).Status);

        // And the reverse: searching "Nirvana" must not match "Nirvana (UK)".
        var ukService = Service(db, DeezerWith("Nirvana (UK)", "dz-uk"), SpotifyWith("Nirvana (UK)", "sp-uk"));
        Assert.Equal("unmatched", (await ukService.BuildAsync(JointSources.Deezer, "Nirvana", default)).Status);
        Assert.Equal("unmatched", (await ukService.BuildAsync(JointSources.Spotify, "Nirvana", default)).Status);
    }

    [Fact]
    public async Task HomonymCandidatesPickTheArtistWhoseReleasesOverlapDiscogs_AndReturnUnmatchedWhenNoneOverlap()
    {
        await using var db = ArtistTestKit.NewContext();
        var artist = new CatalogArtist
        {
            DiscogsId = 1001,
            Name = "X",
            NameKey = CatalogKeys.NameKey("X"),
            CreatedAtUtc = DateTime.UtcNow,
        };
        var master = new CatalogMaster
        {
            DiscogsId = 2001,
            Title = "Los Angeles",
            TitleKey = CatalogKeys.TitleKey("Los Angeles"),
            CreatedAtUtc = DateTime.UtcNow,
        };
        db.CatalogArtists.Add(artist);
        db.CatalogMasters.Add(master);
        await db.SaveChangesAsync();
        db.CatalogDiscographyEntries.Add(new CatalogDiscographyEntry
        {
            OwnerKind = CatalogDiscographyOwner.Artist,
            OwnerId = artist.Id,
            ItemKind = CatalogEntityKind.Master,
            ItemDiscogsId = master.DiscogsId,
            MasterId = master.Id,
            Role = "Main",
            SeenAtUtc = DateTime.UtcNow,
        });
        await db.SaveChangesAsync();

        var deezer = new FakeDeezerCatalogService();
        deezer.ArtistSearchResults.AddRange([
            new DeezerArtistCandidate("X", null, "dz-wrong", 900_000, 10),
            new DeezerArtistCandidate("X", null, "dz-right", 120_000, 8),
        ]);
        deezer.ArtistReleases["dz-wrong"] = [ArtistTestKit.Release("dw1", "Blue Blood")];
        deezer.ArtistReleases["dz-right"] = [ArtistTestKit.Release("dr1", "Los Angeles (Remastered)"), ArtistTestKit.Release("dr2", "Wild Gift")];

        var spotify = new StubSpotify
        {
            Artists =
            [
                new SpotifyArtistSearchHit("sp-wrong", "X", 900_000, null),
                new SpotifyArtistSearchHit("sp-right", "X", 120_000, null),
            ],
            AlbumsByArtist =
            {
                ["sp-wrong"] = [new SpotifyArtistAlbum("sw1", "Blue Blood", ["X"], "album", "1989-04-21", null)],
                ["sp-right"] =
                [
                    new SpotifyArtistAlbum("sr1", "Los Angeles (Deluxe)", ["X"], "album", "1980-04-26", null),
                    new SpotifyArtistAlbum("sr2", "Wild Gift", ["X"], "album", "1981-05-01", null),
                ],
            },
        };

        var service = Service(db, deezer, spotify);
        var dzSection = await service.BuildAsync(JointSources.Deezer, "X (2)", default, artist.Id);
        var spSection = await service.BuildAsync(JointSources.Spotify, "X (2)", default, artist.Id);

        Assert.Equal("ok", dzSection.Status);
        Assert.Equal("dz-right", dzSection.MatchedId);
        Assert.DoesNotContain(dzSection.Releases, r => r.Title == "Blue Blood");
        Assert.Equal(2, dzSection.Releases.Count);

        Assert.Equal("ok", spSection.Status);
        Assert.Equal("sp-right", spSection.MatchedId);
        Assert.DoesNotContain(spSection.Releases, r => r.Title == "Blue Blood");
        Assert.Equal(2, spSection.Releases.Count);

        // When no candidate's releases overlap Discogs, return unmatched rather than the popular homonym.
        deezer.ArtistReleases["dz-right"] = [ArtistTestKit.Release("dr3", "Completely Unrelated")];
        spotify.AlbumsByArtist["sp-right"] = [new SpotifyArtistAlbum("sr3", "Completely Unrelated", ["X"], "album", "1999", null)];

        Assert.Equal("unmatched", (await service.BuildAsync(JointSources.Deezer, "X (2)", default, artist.Id)).Status);
        Assert.Equal("unmatched", (await service.BuildAsync(JointSources.Spotify, "X (2)", default, artist.Id)).Status);
    }

    [Fact]
    public async Task HomonymCandidatesRequireUniqueHighestPositiveDiscogsOverlap()
    {
        await using var db = ArtistTestKit.NewContext();
        var artist = new CatalogArtist
        {
            DiscogsId = 3101,
            Name = "X",
            NameKey = CatalogKeys.NameKey("X"),
            CreatedAtUtc = DateTime.UtcNow,
        };
        db.CatalogArtists.Add(artist);
        var titles = new[] { "Los Angeles", "Wild Gift", "Blue Blood" };
        foreach (var (title, index) in titles.Select((title, index) => (title, index)))
        {
            var master = new CatalogMaster
            {
                DiscogsId = 3201 + index,
                Title = title,
                TitleKey = CatalogKeys.TitleKey(title),
                CreatedAtUtc = DateTime.UtcNow,
            };
            db.CatalogMasters.Add(master);
            await db.SaveChangesAsync();
            db.CatalogDiscographyEntries.Add(new CatalogDiscographyEntry
            {
                OwnerKind = CatalogDiscographyOwner.Artist,
                OwnerId = artist.Id,
                ItemKind = CatalogEntityKind.Master,
                ItemDiscogsId = master.DiscogsId,
                MasterId = master.Id,
                Role = "Main",
                SeenAtUtc = DateTime.UtcNow,
            });
        }
        await db.SaveChangesAsync();

        var deezer = new FakeDeezerCatalogService();
        var spotify = new StubSpotify();
        var service = Service(db, deezer, spotify);

        // Equal positive scores stay ambiguous regardless of search order or popularity.
        foreach (var reverse in new[] { false, true })
        {
            var dzCandidates = new[]
            {
                new DeezerArtistCandidate("X", null, "dz-la", reverse ? 100 : 900, 1),
                new DeezerArtistCandidate("X", null, "dz-wild", reverse ? 900 : 100, 1),
            };
            var spCandidates = new[]
            {
                new SpotifyArtistSearchHit("sp-la", "X", reverse ? 100 : 900, null),
                new SpotifyArtistSearchHit("sp-wild", "X", reverse ? 900 : 100, null),
            };
            deezer.ArtistSearchResults.Clear();
            deezer.ArtistSearchResults.AddRange(reverse ? dzCandidates.Reverse() : dzCandidates);
            deezer.ArtistReleases["dz-la"] = [ArtistTestKit.Release("dz-la-1", "Los Angeles")];
            deezer.ArtistReleases["dz-wild"] = [ArtistTestKit.Release("dz-wild-1", "Wild Gift")];
            spotify.Artists = reverse ? spCandidates.Reverse().ToList() : spCandidates.ToList();
            spotify.AlbumsByArtist["sp-la"] = [new SpotifyArtistAlbum("sp-la-1", "Los Angeles", ["X"], "album", "1980", null)];
            spotify.AlbumsByArtist["sp-wild"] = [new SpotifyArtistAlbum("sp-wild-1", "Wild Gift", ["X"], "album", "1981", null)];

            var dzTie = await service.BuildAsync(JointSources.Deezer, "X (2)", default, artist.Id);
            var spTie = await service.BuildAsync(JointSources.Spotify, "X (2)", default, artist.Id);
            Assert.Equal("unmatched", dzTie.Status);
            Assert.Null(dzTie.MatchedId);
            Assert.Empty(dzTie.Releases);
            Assert.Equal("unmatched", spTie.Status);
            Assert.Null(spTie.MatchedId);
            Assert.Empty(spTie.Releases);
        }

        // A third candidate encountered after the tie wins once it proves a strictly higher overlap.
        deezer.ArtistSearchResults.Clear();
        deezer.ArtistSearchResults.AddRange([
            new DeezerArtistCandidate("X", null, "dz-la", 900, 1),
            new DeezerArtistCandidate("X", null, "dz-wild", 800, 1),
            new DeezerArtistCandidate("X", null, "dz-best", 700, 1),
        ]);
        deezer.ArtistReleases["dz-best"] = [
            ArtistTestKit.Release("dz-best-1", "Los Angeles"),
            ArtistTestKit.Release("dz-best-2", "Wild Gift"),
        ];
        spotify.Artists = [
            new SpotifyArtistSearchHit("sp-la", "X", 900, null),
            new SpotifyArtistSearchHit("sp-wild", "X", 800, null),
            new SpotifyArtistSearchHit("sp-best", "X", 700, null),
        ];
        spotify.AlbumsByArtist["sp-best"] = [
            new SpotifyArtistAlbum("sp-best-1", "Los Angeles", ["X"], "album", "1980", null),
            new SpotifyArtistAlbum("sp-best-2", "Wild Gift", ["X"], "album", "1981", null),
        ];

        var dzBest = await service.BuildAsync(JointSources.Deezer, "X (2)", default, artist.Id);
        var spBest = await service.BuildAsync(JointSources.Spotify, "X (2)", default, artist.Id);
        Assert.Equal("ok", dzBest.Status);
        Assert.Equal("dz-best", dzBest.MatchedId);
        Assert.Equal(2, dzBest.Releases.Count);
        Assert.Equal("ok", spBest.Status);
        Assert.Equal("sp-best", spBest.MatchedId);
        Assert.Equal(2, spBest.Releases.Count);
    }

    [Fact]
    public async Task DisambiguatedArtistWithoutDiscogsOverlapReturnsUnmatchedEvenWithSingleProviderCandidate()
    {
        await using var db = ArtistTestKit.NewContext();
        var service = Service(db, DeezerWith("Daft Punk"), SpotifyWith("Daft Punk"));

        // Raw "(2)" suffix without Discogs discography confirmation must not blindly attach the famous homonym.
        Assert.Equal("unmatched", (await service.BuildAsync(JointSources.Deezer, "Daft Punk (2)", default)).Status);
        Assert.Equal("unmatched", (await service.BuildAsync(JointSources.Spotify, "Daft Punk (2)", default)).Status);

        // Stored CatalogArtist whose raw Discogs snapshot had "(2)" also triggers the homonym guard.
        var artist = new CatalogArtist
        {
            DiscogsId = 5555,
            Name = "Daft Punk",
            NameKey = CatalogKeys.NameKey("Daft Punk"),
            CreatedAtUtc = DateTime.UtcNow,
        };
        db.CatalogArtists.Add(artist);
        db.CatalogRawSnapshots.Add(new CatalogRawSnapshot
        {
            ResourceKind = "artist",
            DiscogsId = 5555,
            PayloadHash = "abc",
            PayloadJson = """{"id":5555,"name":"Daft Punk (2)"}""",
            MapperVersion = 1,
            FetchedAtUtc = DateTime.UtcNow,
        });
        await db.SaveChangesAsync();

        Assert.Equal("unmatched", (await service.BuildAsync(JointSources.Deezer, "Daft Punk", default, artist.Id)).Status);
        Assert.Equal("unmatched", (await service.BuildAsync(JointSources.Spotify, "Daft Punk", default, artist.Id)).Status);
    }

    [Fact]
    public async Task StoredExternalIdsBypassProviderSearchDirectly()
    {
        await using var db = ArtistTestKit.NewContext();
        var artist = new CatalogArtist
        {
            DiscogsId = 777,
            Name = "X",
            NameKey = CatalogKeys.NameKey("X"),
            CreatedAtUtc = DateTime.UtcNow,
        };
        db.CatalogArtists.Add(artist);
        await db.SaveChangesAsync();
        db.CatalogExternalIds.AddRange([
            new CatalogExternalId { EntityKind = CatalogEntityKind.Artist, EntityId = artist.Id, Provider = "Spotify", ExternalId = "sp-exact", Source = "manual", CreatedAtUtc = DateTime.UtcNow },
            new CatalogExternalId { EntityKind = CatalogEntityKind.Artist, EntityId = artist.Id, Provider = "Deezer", ExternalId = "dz-exact", Source = "manual", CreatedAtUtc = DateTime.UtcNow },
        ]);
        await db.SaveChangesAsync();

        var deezer = new FakeDeezerCatalogService { ArtistSearchError = new InvalidOperationException("should not search") };
        deezer.ArtistReleases["dz-exact"] = [ArtistTestKit.Release("a1", "Los Angeles")];
        var spotify = new StubSpotify
        {
            SearchError = new InvalidOperationException("should not search"),
            AlbumsByArtist = { ["sp-exact"] = [new SpotifyArtistAlbum("s1", "Los Angeles", ["X"], "album", "1980", null)] },
        };

        var service = Service(db, deezer, spotify);
        var dz = await service.BuildAsync(JointSources.Deezer, "X (2)", default, artist.Id);
        var sp = await service.BuildAsync(JointSources.Spotify, "X (2)", default, artist.Id);

        Assert.Equal("ok", dz.Status);
        Assert.Equal("dz-exact", dz.MatchedId);
        Assert.Equal("Los Angeles", Assert.Single(dz.Releases).Title);
        Assert.Equal("ok", sp.Status);
        Assert.Equal("sp-exact", sp.MatchedId);
        Assert.Equal("Los Angeles", Assert.Single(sp.Releases).Title);
    }

    [Fact]
    public async Task MultiPageSpotifyDiscographyIsFetchedAndGroupedCleanly()
    {
        await using var db = ArtistTestKit.NewContext();
        var handler = new QueuedHttpHandler();
        handler.EnqueueJson("""{"access_token":"tok","token_type":"Bearer","expires_in":3600}""");
        handler.EnqueueJson("""{"artists":{"items":[{"id":"sp-42","name":"Aphex Twin","followers":{"total":2000000}}]}}""");
        handler.EnqueueJson(
            """{"items":[{"id":"alb-1","name":"Selected Ambient Works 85-92","album_type":"album","release_date":"1992-11-09","artists":[{"name":"Aphex Twin"}],"images":[{"url":"https://i/1.jpg"}]}],"next":"https://api.spotify.com/v1/artists/sp-42/albums?offset=50&limit=50"}""");
        handler.EnqueueJson(
            """{"items":[{"id":"alb-2","name":"Richard D. James Album","album_type":"album","release_date":"1996-11-04","artists":[{"name":"Aphex Twin"}]},{"id":"alb-3","name":"Windowlicker","album_type":"single","release_date":"1999-03-22","artists":[{"name":"Aphex Twin"}]}],"next":null}""");

        using var cache = new MemoryCache(new MemoryCacheOptions());
        var opts = Microsoft.Extensions.Options.Options.Create(ArtistTestKit.EnricherOptions(o => o.SpotifyApiRequestsPerSecond = 20));
        var api = new SpotifyClientCredentialsClient(new HttpClient(handler), cache, opts, NullLogger<SpotifyClientCredentialsClient>.Instance, TimeProvider.System);
        var spotifyService = new SpotifyCatalogSearchService(api, cache, opts);

        var section = await Service(db, new FakeDeezerCatalogService(), spotifyService).BuildAsync(JointSources.Spotify, "Aphex Twin", default);

        Assert.Equal("ok", section.Status);
        Assert.Equal("sp-42", section.MatchedId);
        Assert.Equal("Aphex Twin", section.MatchedName);
        Assert.Equal(["Windowlicker", "Richard D. James Album", "Selected Ambient Works 85-92"], section.Releases.Select(r => r.Title));
        Assert.Equal(["single", "album", "album"], section.Releases.Select(r => r.Kind));
    }

    [Fact]
    public async Task HungProviderTurnsIntoFailedWhenSourceTimeoutExpires()
    {
        await using var db = ArtistTestKit.NewContext();
        var hungSpotify = new StubSpotify { Delay = TimeSpan.FromSeconds(5) };
        var service = Service(db, new FakeDeezerCatalogService(), hungSpotify, timeout: TimeSpan.FromMilliseconds(40));

        var section = await service.BuildAsync(JointSources.Spotify, "Daft Punk", default);

        Assert.Equal("failed", section.Status);
        Assert.Empty(section.Releases);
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
    public async Task EndpointRejectsAnUnknownSourceEmptyNameOrInvalidArtistId()
    {
        await using var db = ArtistTestKit.NewContext();
        var service = Service(db, DeezerWith(), SpotifyWith());

        var viewer = new TestCurrentUserAccessor(TestCurrentUserAccessor.OwnerUser);
        Assert.Equal(400, ((IStatusCodeHttpResult)await CatalogEndpoints.GetJointArtistSection("discogs", "x", null, service, viewer, default)).StatusCode);
        Assert.Equal(400, ((IStatusCodeHttpResult)await CatalogEndpoints.GetJointArtistSection("spotify", " ", null, service, viewer, default)).StatusCode);
        Assert.Equal(400, ((IStatusCodeHttpResult)await CatalogEndpoints.GetJointArtistSection("spotify", "Daft Punk", 0, service, viewer, default)).StatusCode);
        Assert.IsAssignableFrom<IValueHttpResult>(await CatalogEndpoints.GetJointArtistSection("spotify", "Daft Punk", null, service, viewer, default));
    }

    [Fact]
    public async Task JointArtistReadRequiresAdmin()
    {
        await using var db = ArtistTestKit.NewContext();
        var service = Service(db, DeezerWith(), SpotifyWith());

        Assert.Equal(401, ((IStatusCodeHttpResult)await CatalogEndpoints.GetJointArtistSection(
            "spotify", "Daft Punk", null, service, new TestCurrentUserAccessor(), default)).StatusCode);
        Assert.Equal(403, ((IStatusCodeHttpResult)await CatalogEndpoints.GetJointArtistSection(
            "spotify", "Daft Punk", null, service,
            new TestCurrentUserAccessor(TestCurrentUserAccessor.FriendUser), default)).StatusCode);
        Assert.IsAssignableFrom<IValueHttpResult>(await CatalogEndpoints.GetJointArtistSection(
            "spotify", "Daft Punk", null, service,
            new TestCurrentUserAccessor(TestCurrentUserAccessor.OwnerUser), default));
    }

    [Fact]
    public async Task SpotifyReturningNullOrRateLimitLeavesDeezerIntact()
    {
        await using var db = ArtistTestKit.NewContext();
        var spotifyNull = new StubSpotify { Artists = null };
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
    public async Task SpotifyEditionGroupingPrefersDatedEditionAndFallsBackForCoverArt()
    {
        await using var db = ArtistTestKit.NewContext();
        var spotify = new StubSpotify
        {
            Artists = [new SpotifyArtistSearchHit("sp-daft", "Daft Punk", 1000, null)],
            AlbumsByArtist =
            {
                ["sp-daft"] =
                [
                    new SpotifyArtistAlbum("s-nodate", "Discovery (Deluxe)", ["Daft Punk"], "album", null, "https://i/deluxe.jpg"),
                    new SpotifyArtistAlbum("s-dated", "Discovery", ["Daft Punk"], "album", "2001-03-12", null),
                ],
            },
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

        var json = JsonSerializer.SerializeToElement(((IValueHttpResult)result).Value);
        Assert.Equal(2, json.GetProperty("queued").GetInt32());
        Assert.True(json.GetProperty("jobStarted").GetBoolean());
        Assert.Equal(2, db.WishlistItems.Count(w => w.Album == "Random Access Memories"));
    }

    [Fact]
    public async Task QueueSpotifyAlbumGuardsDisabledOutageAndMalformedPayloadPaths()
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

        foreach (Exception error in new Exception[]
        {
            new HttpRequestException("spotify down"),
            new JsonException("malformed json"),
            new InvalidOperationException("wrong json shape"),
        })
        {
            var failingSpotify = new StubSpotify { DetailError = error };
            Assert.Equal(503, ((IStatusCodeHttpResult)await CatalogEndpoints.QueueSpotifyAlbum(
                new("Daft Punk", ["s2"], "album"), failingSpotify, creds, queuer, user, jobs,
                Microsoft.Extensions.Options.Options.Create(Enabled), default)).StatusCode);
        }
    }

    [Fact]
    public async Task SpotifyInterfaceDefaultMethodsReturnNullConsistentWithFailure()
    {
        ISpotifyCatalogSearchService minimal = new MinimalSpotify();
        Assert.Null(await minimal.SearchArtistsAsync("id", "secret", "Daft Punk"));
        Assert.Null(await minimal.GetArtistAlbumsAsync("id", "secret", "sp1"));
    }

    private sealed class StubCredentials((string? Id, string? Secret) pair) : ISpotifyAppCredentialsProvider
    {
        public Task<(string? ClientId, string? ClientSecret)> ResolveAsync(CancellationToken ct = default) =>
            Task.FromResult((pair.Id, pair.Secret));
    }

    private sealed class MinimalSpotify : ISpotifyCatalogSearchService
    {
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
        public Task<SpotifyAlbumDetail?> GetAlbumAsync(string clientId, string clientSecret, string albumId, CancellationToken ct = default) =>
            Task.FromResult<SpotifyAlbumDetail?>(null);
        public Task<string?> SearchTrackIdByIsrcAsync(string clientId, string clientSecret, string isrc, CancellationToken ct = default) =>
            Task.FromResult<string?>(null);
    }

    private sealed class StubSpotify : ISpotifyCatalogSearchService
    {
        public IReadOnlyList<SpotifyArtistSearchHit>? Artists { get; set; } = [];
        public Dictionary<string, IReadOnlyList<SpotifyArtistAlbum>?> AlbumsByArtist { get; } = new(StringComparer.Ordinal);
        public Exception? SearchError { get; set; }
        public Exception? DetailError { get; set; }
        public TimeSpan? Delay { get; set; }
        public Dictionary<string, SpotifyAlbumDetail> Details { get; } = new();

        public async Task<IReadOnlyList<SpotifyArtistSearchHit>?> SearchArtistsAsync(string clientId, string clientSecret, string query, CancellationToken ct = default)
        {
            if (Delay is { } delay) await Task.Delay(delay, ct);
            if (SearchError is { } error) throw error;
            return Artists;
        }

        public async Task<IReadOnlyList<SpotifyArtistAlbum>?> GetArtistAlbumsAsync(string clientId, string clientSecret, string spotifyArtistId, CancellationToken ct = default)
        {
            if (Delay is { } delay) await Task.Delay(delay, ct);
            return AlbumsByArtist.TryGetValue(spotifyArtistId, out var albums) ? albums : [];
        }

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

    private sealed class QueuedHttpHandler : HttpMessageHandler
    {
        private readonly Queue<HttpResponseMessage> _responses = new();

        public void EnqueueJson(string json) =>
            _responses.Enqueue(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json")
            });

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(_responses.Dequeue());
    }
}
