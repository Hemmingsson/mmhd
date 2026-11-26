using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using MusicHoarder.Api.Enrichment;
using MusicHoarder.Api.Options;
using MusicHoarder.Api.Persistence;
using MusicHoarder.Api.Spotify;
using MusicHoarder.Api.Tests.Auth;
using MusicHoarder.Api.Tests.Playback;

namespace MusicHoarder.Api.Tests.Spotify;

public class SpotifyApiServiceTests
{
    [Fact]
    public async Task AccountRevisionSurvivesRefreshTokenRotationButChangesOnReconnectOrCredentialChange()
    {
        await using var db = CreateDb();
        SeedConnectedSettings(db);
        var service = CreateService(db);

        var connectedRevision = await service.GetAccountRevisionAsync();
        var settings = await db.SpotifySettings.SingleAsync();
        settings.RefreshToken = "rotated-refresh-token";
        await db.SaveChangesAsync();
        Assert.Equal(connectedRevision, await service.GetAccountRevisionAsync());

        settings.ConnectedAtUtc = settings.ConnectedAtUtc!.Value.AddMinutes(1);
        await db.SaveChangesAsync();
        var reconnectedRevision = await service.GetAccountRevisionAsync();
        Assert.NotEqual(connectedRevision, reconnectedRevision);

        settings.ClientId = "new-client-id";
        await db.SaveChangesAsync();
        Assert.NotEqual(reconnectedRevision, await service.GetAccountRevisionAsync());
    }

    [Fact]
    public async Task GetPlaylists_DoesNotCacheResponseAcrossConnectionChangeAndUsesNewRevisionCache()
    {
        await using var db = CreateDb();
        SeedConnectedSettings(db);
        var settings = await db.SpotifySettings.SingleAsync();
        var handler = new ConnectionChangingHandler(() =>
        {
            settings.ConnectedAtUtc = settings.ConnectedAtUtc!.Value.AddMinutes(1);
            db.SaveChanges();
        }, """{"items":[{"id":"pl","name":"Road trip","items":{"total":1}}],"next":null}""");
        var service = CreateService(db, handler);

        await Assert.ThrowsAsync<SpotifyAccountChangedException>(() => service.GetPlaylistsAsync());
        var second = await service.GetPlaylistsAsync();
        var cached = await service.GetPlaylistsAsync();

        Assert.Equal(2, handler.SendCount);
        Assert.Single(second.Items);
        Assert.Single(cached.Items);
    }

    [Fact]
    public async Task GetLikedSongs_WhenNotConnected_ThrowsSpotifyNotConnectedException()
    {
        await using var db = CreateDb();
        var service = CreateService(db);

        await Assert.ThrowsAsync<SpotifyNotConnectedException>(
            () => service.GetLikedSongsAsync());
    }

    [Fact]
    public async Task GetLikedSongs_WhenCatalogOpensLongSharedCooldown_ThrowsAccountRateLimitWithoutSendingRequest()
    {
        await using var db = CreateDb();
        SeedConnectedSettings(db);
        var clock = new ManualTimeProvider(new DateTimeOffset(2026, 11, 26, 12, 0, 0, TimeSpan.Zero));
        var enricherOptions = Microsoft.Extensions.Options.Options.Create(new MusicEnricherOptions
        {
            SourceDirectory = "/s",
            DestinationDirectory = "/d",
            SpotifyApiRequestsPerSecond = 20,
            SpotifyApiMaxInlineRetryAfterSeconds = 30
        });
        var coordinator = new SpotifyRequestCoordinator(enricherOptions, clock);
        using var quota = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
        quota.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromHours(2));
        quota.Content = new StringContent("{\"error\":{\"reason\":\"QUOTA_EXCEEDED\"}}");
        await coordinator.RegisterRateLimitAsync(quota, "albums", "client_credentials", CancellationToken.None);
        var handler = new RequestCapturingHandler(HttpStatusCode.OK, "{}");
        var service = CreateService(db, handler, coordinator: coordinator, timeProvider: clock);

        var exception = await Assert.ThrowsAsync<SpotifyRateLimitException>(() => service.GetLikedSongsAsync());

        Assert.Equal(HttpStatusCode.TooManyRequests, exception.StatusCode);
        Assert.Equal(TimeSpan.FromHours(2), exception.RetryAfter);
        Assert.Equal(0, handler.SendCount);
        Assert.Null(handler.LastRequestUrl);
    }

    [Fact]
    public async Task Account_and_catalog_wire_requests_share_one_paced_timeline()
    {
        await using var db = CreateDb();
        SeedConnectedSettings(db);
        var clock = new AdvancingTimeProvider(new DateTimeOffset(2026, 11, 26, 12, 0, 0, TimeSpan.Zero));
        var options = CreateSpotifyOptions(maxInlineSeconds: 30, requestsPerSecond: 1);
        var coordinator = new SpotifyRequestCoordinator(options, clock);
        var handler = new CoordinatedSpotifyHandler(clock);
        var account = CreateService(db, handler, coordinator: coordinator, timeProvider: clock);
        var catalog = CreateCatalogClient(handler, coordinator, clock, options);

        var accountCall = account.GetLikedSongsAsync();
        await WaitUntilAsync(() => handler.ApiRequests.Count == 1);
        var catalogCall = catalog.GetJsonAsync("catalog-client", "secret", "https://api.spotify.com/v1/tracks/catalog-track", CancellationToken.None);
        await clock.WaitForTimerAsync();
        clock.Advance(TimeSpan.FromSeconds(1));

        await Task.WhenAll(accountCall, catalogCall);
        var requests = handler.ApiRequests.OrderBy(request => request.At).ToArray();
        Assert.Equal(2, requests.Length);
        Assert.Contains(requests, request => request.Url.Contains("/me/tracks", StringComparison.Ordinal));
        Assert.Contains(requests, request => request.Url.EndsWith("/tracks/catalog-track", StringComparison.Ordinal));
        Assert.True(requests[1].At - requests[0].At >= TimeSpan.FromSeconds(1),
            $"Shared coordinator allowed wire attempts only {requests[1].At - requests[0].At} apart.");
    }

    [Fact]
    public async Task Catalog_401_retry_uses_a_new_paced_wire_slot()
    {
        var clock = new AdvancingTimeProvider(new DateTimeOffset(2026, 11, 26, 12, 0, 0, TimeSpan.Zero));
        var options = CreateSpotifyOptions(maxInlineSeconds: 30, requestsPerSecond: 1);
        var coordinator = new SpotifyRequestCoordinator(options, clock);
        var handler = new CoordinatedSpotifyHandler(clock)
        {
            ApiResponse = (request, attempt) => attempt == 1
                ? new HttpResponseMessage(HttpStatusCode.Unauthorized)
                : Json(HttpStatusCode.OK, "{\"id\":\"catalog-track\"}")
        };
        var catalog = CreateCatalogClient(handler, coordinator, clock, options);

        var call = catalog.GetJsonAsync("catalog-client", "secret", "https://api.spotify.com/v1/tracks/catalog-track", CancellationToken.None);
        await WaitUntilAsync(() => handler.ApiRequests.Count == 1);
        await clock.WaitForTimerAsync();
        clock.Advance(TimeSpan.FromSeconds(1));

        Assert.Equal("{\"id\":\"catalog-track\"}", await call);
        var requests = handler.ApiRequests.ToArray();
        Assert.Equal(2, requests.Length);
        Assert.Equal(HttpStatusCode.Unauthorized, requests[0].Status);
        Assert.Equal(HttpStatusCode.OK, requests[1].Status);
        Assert.True(requests[1].At - requests[0].At >= TimeSpan.FromSeconds(1));
    }

    [Fact]
    public async Task Account_and_catalog_retries_share_default_one_per_second_wire_timeline()
    {
        await using var db = CreateDb();
        SeedConnectedSettings(db);
        var clock = new AdvancingTimeProvider(new DateTimeOffset(2026, 11, 26, 12, 0, 0, TimeSpan.Zero));
        var options = CreateSpotifyOptions(maxInlineSeconds: 30, requestsPerSecond: 1);
        var coordinator = new SpotifyRequestCoordinator(options, clock);
        var handler = new CoordinatedSpotifyHandler(clock)
        {
            ApiResponse = (request, attempt) => attempt == 1
                ? new HttpResponseMessage(HttpStatusCode.Unauthorized)
                : request.RequestUri!.AbsolutePath.EndsWith("/me/tracks", StringComparison.Ordinal)
                    ? Json(HttpStatusCode.OK, "{\"total\":0,\"items\":[]}")
                    : Json(HttpStatusCode.OK, "{\"id\":\"catalog-track\"}")
        };
        var account = CreateService(db, handler, oauthHandler: handler, coordinator: coordinator, timeProvider: clock);
        var catalog = CreateCatalogClient(handler, coordinator, clock, options);

        var accountCall = account.GetLikedSongsAsync();
        var catalogCall = catalog.GetJsonAsync("catalog-client", "secret", "https://api.spotify.com/v1/tracks/catalog-track", CancellationToken.None);
        var all = Task.WhenAll(accountCall, catalogCall);
        await DriveClockUntilCompleteAsync(all, clock);
        await all;

        var requests = handler.ApiRequests.OrderBy(request => request.At).ToArray();
        Assert.Equal(4, requests.Length);
        Assert.Equal(2, requests.Count(request => request.Status == HttpStatusCode.Unauthorized));
        Assert.All(requests.Zip(requests.Skip(1)), pair =>
            Assert.True(pair.Second.At - pair.First.At >= TimeSpan.FromSeconds(1),
                $"Shared coordinator allowed Web API attempts only {pair.Second.At - pair.First.At} apart."));
        Assert.Equal(3, handler.TokenRequestCount); // OAuth exchanges are not Web API quota attempts (account refresh + catalog credentials and refresh).
    }

    [Fact]
    public async Task GetPlaylists_ConcurrentCallersShareOneCompletePagination()
    {
        await using var db = CreateDb();
        SeedConnectedSettings(db);
        var handler = new PlaylistGateHandler();
        var service = CreateService(db, handler);
        var first = service.GetPlaylistsAsync();
        await handler.FirstPageEntered.Task;
        var second = service.GetPlaylistsAsync();
        handler.ReleaseFirstPage();

        var results = await Task.WhenAll(first, second);

        Assert.All(results, result => Assert.Equal(new[] { "first", "second" }, result.Items.Select(item => item.SpotifyId)));
        Assert.Equal(2, handler.ApiRequests);
    }

    [Fact]
    public async Task GetPlaylists_CancelledQueuedCallerDoesNotSplitGateOrInvalidateSurvivor()
    {
        await using var db = CreateDb();
        SeedConnectedSettings(db);
        var handler = new PlaylistGateHandler();
        var service = CreateService(db, handler);
        var first = service.GetPlaylistsAsync();
        await handler.FirstPageEntered.Task;
        using var cancelled = new CancellationTokenSource();
        var queued = service.GetPlaylistsAsync(cancelled.Token);
        cancelled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => queued);
        var survivor = service.GetPlaylistsAsync();
        handler.ReleaseFirstPage();

        var result = await survivor;
        await first;

        Assert.Equal(new[] { "first", "second" }, result.Items.Select(item => item.SpotifyId));
        Assert.Equal(2, handler.ApiRequests);
        Assert.Equal(result.Items.Select(item => item.SpotifyId), (await service.GetPlaylistsAsync()).Items.Select(item => item.SpotifyId));
    }

    [Fact]
    public async Task GetPlaylists_AccountSwitchDuringPaginationDiscardsOldPrefix()
    {
        await using var db = CreateDb();
        SeedConnectedSettings(db);
        var settings = await db.SpotifySettings.SingleAsync();
        var handler = new AccountSwitchPaginationHandler(() =>
        {
            settings.ConnectedAtUtc = settings.ConnectedAtUtc!.Value.AddMinutes(1);
            db.SaveChanges();
        });
        var service = CreateService(db, handler);

        await Assert.ThrowsAsync<SpotifyAccountChangedException>(() => service.GetPlaylistsAsync());
        var fresh = await service.GetPlaylistsAsync();

        Assert.Equal(new[] { "new-account" }, fresh.Items.Select(item => item.SpotifyId));
        Assert.Equal(3, handler.ApiRequests);
        Assert.DoesNotContain(fresh.Items, item => item.SpotifyId == "old-prefix");
    }

    [Fact]
    public async Task GetPlaylists_OverflowThen429NeverPublishesTailOnlyRecovery()
    {
        await using var db = CreateDb();
        SeedConnectedSettings(db);
        var clock = new AdvancingTimeProvider(new DateTimeOffset(2026, 11, 26, 12, 0, 0, TimeSpan.Zero));
        var options = CreateSpotifyOptions(maxInlineSeconds: 0);
        var handler = new OverflowPlaylistHandler();
        var service = CreateService(db, handler, coordinator: new SpotifyRequestCoordinator(options, clock), timeProvider: clock, enricherOptions: options);
        var initial = service.GetPlaylistsAsync();
        for (var request = 1; request <= 2; request++)
        {
            await WaitUntilAsync(() => handler.RequestCount >= request);
            await clock.WaitForTimerAsync();
            clock.Advance(TimeSpan.FromMilliseconds(100));
        }
        await WaitUntilAsync(() => handler.RequestCount >= 3);
        await Assert.ThrowsAsync<SpotifyRateLimitException>(() => initial);

        clock.Advance(TimeSpan.FromSeconds(1));
        var resumed = service.GetPlaylistsAsync();
        var complete = await resumed;

        Assert.Equal("restarted-from-first-page", complete.Items[0].SpotifyId);
        Assert.Equal(0, handler.TailOnlyRecoveries);
        Assert.True(handler.FirstPageRequests >= 2);
    }

    [Fact]
    public async Task Pacing_waiter_observes_new_cooldown_then_recovers_after_clock_advance()
    {
        await using var db = CreateDb();
        SeedConnectedSettings(db);
        var clock = new AdvancingTimeProvider(new DateTimeOffset(2026, 11, 26, 12, 0, 0, TimeSpan.Zero));
        var options = CreateSpotifyOptions(maxInlineSeconds: 30);
        var coordinator = new SpotifyRequestCoordinator(options, clock);
        var handler = new CoordinatedSpotifyHandler(clock) { GateFirstApiResponse = true };
        var account = CreateService(db, handler, coordinator: coordinator, timeProvider: clock);
        var catalog = CreateCatalogClient(handler, coordinator, clock, options);

        var first = account.GetLikedSongsAsync();
        await handler.FirstApiRequest.Task;
        var waitingCatalog = catalog.GetJsonAsync("catalog-client", "secret", "https://api.spotify.com/v1/tracks/catalog-track", CancellationToken.None);
        await clock.WaitForTimerAsync();
        handler.ReleaseFirstApiResponse(HttpStatusCode.TooManyRequests, "{\"error\":{\"reason\":\"QUOTA_EXCEEDED\"}}", TimeSpan.FromHours(2));

        var rateLimited = await Assert.ThrowsAsync<SpotifyRateLimitException>(() => first);
        Assert.Equal(TimeSpan.FromHours(2), rateLimited.RetryAfter);
        clock.Advance(TimeSpan.FromMilliseconds(50));
        var deferredCatalog = await Assert.ThrowsAsync<ProviderRateLimitedException>(() => waitingCatalog);
        Assert.Equal(TimeSpan.FromHours(2) - TimeSpan.FromMilliseconds(50), deferredCatalog.RetryAfter);
        Assert.Single(handler.ApiRequests);
        Assert.True(coordinator.Snapshot.IsCoolingDown);
        Assert.Equal("QUOTA_EXCEEDED", coordinator.Snapshot.Reason);

        clock.Advance(TimeSpan.FromHours(2));
        Assert.Null(coordinator.Snapshot.Reason);
        Assert.Equal(0, coordinator.Snapshot.Waiting);
        var recovered = await account.GetLikedSongsAsync();
        Assert.Equal(0, recovered.Total);
        Assert.Equal(2, handler.ApiRequests.Count);
        Assert.False(coordinator.Snapshot.IsCoolingDown);
        Assert.Null(coordinator.Snapshot.Reason);
    }

    [Fact]
    public async Task Playlist_snapshot_throws_when_second_page_fails_after_retries()
    {
        await using var db = CreateDb();
        SeedConnectedSettings(db);
        var clock = new AdvancingTimeProvider(new DateTimeOffset(2026, 11, 26, 12, 0, 0, TimeSpan.Zero));
        var options = CreateSpotifyOptions(maxInlineSeconds: 30);
        var coordinator = new SpotifyRequestCoordinator(options, clock);
        var handler = new CoordinatedSpotifyHandler(clock)
        {
            ApiResponse = (_, attempt) => attempt == 1
                ? Json(HttpStatusCode.OK, """{"items":[{"id":"first","name":"First","description":null,"images":[],"items":{"total":1}}],"next":"https://api.spotify.com/v1/me/playlists?offset=50"}""")
                : Json(HttpStatusCode.BadGateway, "gateway unavailable")
        };
        var service = CreateService(db, handler, coordinator: coordinator, timeProvider: clock);

        var snapshot = service.GetPlaylistsAsync();
        for (var step = 0; step < 10 && !snapshot.IsCompleted; step++)
        {
            await WaitUntilAsync(() => clock.PendingTimerCount > 0 || snapshot.IsCompleted);
            if (snapshot.IsCompleted) break;
            clock.Advance(TimeSpan.FromSeconds(10));
            await Task.Yield();
        }

        await Assert.ThrowsAsync<HttpRequestException>(() => snapshot);
        Assert.Equal(5, handler.ApiRequests.Count); // first page plus all four attempts for page two
    }

    [Fact]
    public async Task GetLikedSongs_ReturnsParsedTracks()
    {
        await using var db = CreateDb();
        SeedConnectedSettings(db);

        var spotifyResponse = new
        {
            total = 2,
            items = new[]
            {
                new
                {
                    added_at = "2024-01-15T10:00:00Z",
                    track = new
                    {
                        id = "track1",
                        name = "Test Song",
                        duration_ms = 214000,
                        artists = new[] { new { name = "Artist One" }, new { name = "Artist Two" } },
                        album = new
                        {
                            name = "Test Album",
                            images = new[] { new { url = "https://img.spotify.com/album1.jpg", height = 640, width = 640 } }
                        }
                    }
                },
                new
                {
                    added_at = "2024-02-20T15:30:00Z",
                    track = new
                    {
                        id = "track2",
                        name = "Another Song",
                        duration_ms = 180000,
                        artists = new[] { new { name = "Solo Artist" } },
                        album = new
                        {
                            name = "Another Album",
                            images = new[] { new { url = "https://img.spotify.com/album2.jpg", height = 300, width = 300 } }
                        }
                    }
                }
            }
        };

        var handler = new FakeHttpHandler(HttpStatusCode.OK, JsonSerializer.Serialize(spotifyResponse));
        var service = CreateService(db, handler);

        var result = await service.GetLikedSongsAsync(0, 50);

        Assert.Equal(2, result.Total);
        Assert.Equal(0, result.Offset);
        Assert.Equal(50, result.Limit);
        Assert.Equal(2, result.Items.Count);

        Assert.Equal("track1", result.Items[0].SpotifyId);
        Assert.Equal("Test Song", result.Items[0].Title);
        Assert.Equal("Artist One, Artist Two", result.Items[0].Artist);
        Assert.Equal("Test Album", result.Items[0].Album);
        Assert.Equal("https://img.spotify.com/album1.jpg", result.Items[0].AlbumArt);
        Assert.Equal(214000, result.Items[0].DurationMs);

        Assert.Equal("track2", result.Items[1].SpotifyId);
        Assert.Equal("Solo Artist", result.Items[1].Artist);
    }

    [Fact]
    public async Task GetLikedSongs_ClampsLimitTo50()
    {
        await using var db = CreateDb();
        SeedConnectedSettings(db);

        var spotifyResponse = new { total = 0, items = Array.Empty<object>() };
        var handler = new RequestCapturingHandler(HttpStatusCode.OK, JsonSerializer.Serialize(spotifyResponse));
        var service = CreateService(db, handler);

        await service.GetLikedSongsAsync(0, 100);

        Assert.Contains("limit=50", handler.LastRequestUrl!);
    }

    [Fact]
    public async Task GetLikedSongs_ClampsNegativeOffset()
    {
        await using var db = CreateDb();
        SeedConnectedSettings(db);

        var spotifyResponse = new { total = 0, items = Array.Empty<object>() };
        var handler = new RequestCapturingHandler(HttpStatusCode.OK, JsonSerializer.Serialize(spotifyResponse));
        var service = CreateService(db, handler);

        await service.GetLikedSongsAsync(-5, 20);

        Assert.Contains("offset=0", handler.LastRequestUrl!);
    }

    [Fact]
    public async Task GetPlaylists_ReturnsParsedPlaylists()
    {
        await using var db = CreateDb();
        SeedConnectedSettings(db);

        var spotifyResponse = JsonSerializer.Serialize(new
        {
            items = new object[]
            {
                new
                {
                    id = "playlist1",
                    name = "My Playlist",
                    description = "A great playlist",
                    images = new[] { new { url = "https://img.spotify.com/pl1.jpg" } },
                    items = new { total = 42 },
                    owner = new { display_name = "TestUser" }
                },
                new
                {
                    id = "playlist2",
                    name = "Another Playlist",
                    description = "",
                    images = Array.Empty<object>(),
                    items = new { total = 10 },
                    owner = new { display_name = "OtherUser" }
                }
            },
            next = (string?)null
        });

        var handler = new FakeHttpHandler(HttpStatusCode.OK, spotifyResponse);
        var service = CreateService(db, handler);

        var result = await service.GetPlaylistsAsync();

        Assert.Equal(2, result.Items.Count);

        Assert.Equal("playlist1", result.Items[0].SpotifyId);
        Assert.Equal("My Playlist", result.Items[0].Name);
        Assert.Equal("A great playlist", result.Items[0].Description);
        Assert.Equal("https://img.spotify.com/pl1.jpg", result.Items[0].ImageUrl);
        Assert.Equal(42, result.Items[0].TrackCount);
        Assert.Equal("TestUser", result.Items[0].OwnerName);

        Assert.Equal("playlist2", result.Items[1].SpotifyId);
        Assert.Null(result.Items[1].ImageUrl);
    }

    [Fact]
    public async Task GetPlaylists_CachesResponse()
    {
        await using var db = CreateDb();
        SeedConnectedSettings(db);

        var spotifyResponse = new
        {
            items = new[] { new { id = "p1", name = "Cached", description = "", images = Array.Empty<object>(), items = new { total = 5 }, owner = new { display_name = "Me" } } },
            next = (string?)null
        };

        var callCount = 0;
        var handler = new FakeHttpHandler(HttpStatusCode.OK, JsonSerializer.Serialize(spotifyResponse), () => callCount++);
        var service = CreateService(db, handler);

        var first = await service.GetPlaylistsAsync();
        var second = await service.GetPlaylistsAsync();

        Assert.Equal(1, callCount);
        Assert.Equal(first.Items.Count, second.Items.Count);
    }

    [Fact]
    public async Task GetPlaylists_PaginatesThroughAllPages()
    {
        await using var db = CreateDb();
        SeedConnectedSettings(db);

        var page1 = JsonSerializer.Serialize(new
        {
            items = new[] { new { id = "p1", name = "Playlist 1", description = "", images = Array.Empty<object>(), items = new { total = 5 }, owner = new { display_name = "Me" } } },
            next = "https://api.spotify.com/v1/me/playlists?offset=50&limit=50"
        });

        var page2 = JsonSerializer.Serialize(new
        {
            items = new[] { new { id = "p2", name = "Playlist 2", description = "", images = Array.Empty<object>(), items = new { total = 10 }, owner = new { display_name = "Me" } } },
            next = (string?)null
        });

        var handler = new SequentialResponseHandler(new[] { (HttpStatusCode.OK, page1), (HttpStatusCode.OK, page2) });
        var service = CreateService(db, handler);

        var result = await service.GetPlaylistsAsync();

        Assert.Equal(2, result.Items.Count);
        Assert.Equal("p1", result.Items[0].SpotifyId);
        Assert.Equal("p2", result.Items[1].SpotifyId);
    }

    [Fact]
    public async Task GetPlaylists_ResumesAfterPageTwoRateLimitWithoutPublishingPartialResult()
    {
        await using var db = CreateDb();
        SeedConnectedSettings(db);
        var clock = new AdvancingTimeProvider(new DateTimeOffset(2026, 11, 26, 12, 0, 0, TimeSpan.Zero));
        var handler = new PlaylistResumeHandler();
        var options = CreateSpotifyOptions(0);
        var service = CreateService(db, handler, coordinator: new SpotifyRequestCoordinator(options, clock), timeProvider: clock, enricherOptions: options);

        var firstRead = service.GetPlaylistsAsync();
        await DriveClockUntilCompleteAsync(firstRead, clock);
        await Assert.ThrowsAsync<SpotifyRateLimitException>(() => firstRead);

        clock.Advance(TimeSpan.FromSeconds(1));
        var resumed = service.GetPlaylistsAsync();
        await DriveClockUntilCompleteAsync(resumed, clock);
        var complete = await resumed;

        Assert.Equal(new[] { "first", "second" }, complete.Items.Select(item => item.SpotifyId));
        Assert.Equal(4, handler.ApiRequests.Count);
        Assert.Equal(2, handler.ApiRequests.Count(request => request.Contains("?limit=50", StringComparison.Ordinal)));
        Assert.Equal(2, handler.ApiRequests.Count(request => request.Contains("offset=50", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task GetPlaylists_WhenNotConnected_ThrowsSpotifyNotConnectedException()
    {
        await using var db = CreateDb();
        var service = CreateService(db);

        await Assert.ThrowsAsync<SpotifyNotConnectedException>(
            () => service.GetPlaylistsAsync());
    }

    [Fact]
    public async Task GetPlaylistTracks_UsesCurrentItemsEndpointAndParsesItems()
    {
        await using var db = CreateDb();
        SeedConnectedSettings(db);

        var spotifyResponse = new
        {
            total = 1,
            items = new[]
            {
                new
                {
                    added_at = "2024-03-01T12:00:00Z",
                    item = new
                    {
                        id = "ptrack1",
                        name = "Playlist Track",
                        duration_ms = 200000,
                        artists = new[] { new { name = "Playlist Artist" } },
                        album = new
                        {
                            name = "Playlist Album",
                            images = new[] { new { url = "https://img.spotify.com/pa.jpg" } }
                        }
                    }
                }
            }
        };

        var handler = new RequestCapturingHandler(HttpStatusCode.OK, JsonSerializer.Serialize(spotifyResponse));
        var service = CreateService(db, handler);

        var result = await service.GetPlaylistTracksAsync("playlist123", 0, 50);

        Assert.Contains("/playlists/playlist123/items?", handler.LastRequestUrl);
        Assert.Equal(1, result.Total);
        Assert.Equal(0, result.Offset);
        Assert.Equal(50, result.Limit);
        Assert.Single(result.Items);
        Assert.Equal("ptrack1", result.Items[0].SpotifyId);
        Assert.Equal("Playlist Track", result.Items[0].Title);
        Assert.Equal("Playlist Artist", result.Items[0].Artist);
    }

    [Fact]
    public async Task GetPlaylist_ReadsSnapshotIdForCollectionVersionChecks()
    {
        await using var db = CreateDb();
        SeedConnectedSettings(db);
        var response = """{"id":"playlist123","name":"Road trip","snapshot_id":"snap-42","items":{"total":2}}""";
        var handler = new RequestCapturingHandler(HttpStatusCode.OK, response);
        var service = CreateService(db, handler);

        var lookup = await service.GetPlaylistAsync("playlist123");

        Assert.True(lookup.Found);
        Assert.Equal("snap-42", lookup.Playlist?.SnapshotId);
        Assert.Contains("snapshot_id", handler.LastRequestUrl);
    }

    [Fact]
    public async Task GetPlaylistTracks_WhenNotConnected_ThrowsSpotifyNotConnectedException()
    {
        await using var db = CreateDb();
        var service = CreateService(db);

        await Assert.ThrowsAsync<SpotifyNotConnectedException>(
            () => service.GetPlaylistTracksAsync("playlist123"));
    }

    [Fact]
    public async Task GetPlaylistTracks_SkipsNullTracks()
    {
        await using var db = CreateDb();
        SeedConnectedSettings(db);

        var json = """
        {
            "total": 2,
            "items": [
                {
                    "added_at": "2024-01-01T00:00:00Z",
                    "item": null
                },
                {
                    "added_at": "2024-01-02T00:00:00Z",
                    "item": {
                        "id": "valid",
                        "name": "Valid Track",
                        "duration_ms": 100000,
                        "artists": [{"name": "Artist"}],
                        "album": {"name": "Album", "images": []}
                    }
                }
            ]
        }
        """;

        var handler = new FakeHttpHandler(HttpStatusCode.OK, json);
        var service = CreateService(db, handler);

        var result = await service.GetPlaylistTracksAsync("pl1");

        Assert.Single(result.Items);
        Assert.Equal("valid", result.Items[0].SpotifyId);
    }

    [Fact]
    public async Task SendAuthenticatedRequest_Handles429WithRetry()
    {
        await using var db = CreateDb();
        SeedConnectedSettings(db);

        var successResponse = JsonSerializer.Serialize(new { total = 0, items = Array.Empty<object>() });
        var responses = new[]
        {
            (HttpStatusCode.TooManyRequests, "{}", TimeSpan.FromMilliseconds(100)),
            (HttpStatusCode.OK, successResponse, TimeSpan.Zero),
        };

        var handler = new RateLimitHandler(responses);
        var service = CreateService(db, handler);

        var result = await service.GetLikedSongsAsync();
        Assert.Equal(0, result.Total);
    }

    [Fact]
    public async Task SendAuthenticatedRequest_RetriesTransient5xx()
    {
        await using var db = CreateDb();
        SeedConnectedSettings(db);

        var success = JsonSerializer.Serialize(new { total = 0, items = Array.Empty<object>() });
        // A single 502 (Spotify gateway hiccup) must not abort the request — it retries and succeeds.
        var handler = new SequentialResponseHandler(new[]
        {
            (HttpStatusCode.BadGateway, "{}"),
            (HttpStatusCode.OK, success),
        });
        var service = CreateService(db, handler);

        var result = await service.GetLikedSongsAsync();
        Assert.Equal(0, result.Total);
    }

    [Fact]
    public async Task SendAuthenticatedRequest_Handles401WithTokenRefresh()
    {
        await using var db = CreateDb();
        SeedConnectedSettings(db);

        var successResponse = JsonSerializer.Serialize(new { total = 0, items = Array.Empty<object>() });

        var tokenResponse = JsonSerializer.Serialize(new
        {
            access_token = "refreshed-token",
            token_type = "Bearer",
            expires_in = 3600,
        });

        var oauthHandler = new FakeHttpHandler(HttpStatusCode.OK, tokenResponse);
        var apiResponses = new[]
        {
            (HttpStatusCode.Unauthorized, "{}"),
            (HttpStatusCode.OK, successResponse),
        };
        var apiHandler = new SequentialResponseHandler(apiResponses);

        var service = CreateService(db, apiHandler, oauthHandler);

        var result = await service.GetLikedSongsAsync();
        Assert.Equal(0, result.Total);
    }

    private static MusicHoarderDbContext CreateDb()
    {
        var options = new DbContextOptionsBuilder<MusicHoarderDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString("N"))
            .Options;
        return new MusicHoarderDbContext(options);
    }

    private static IOptions<MusicEnricherOptions> CreateSpotifyOptions(int maxInlineSeconds, int requestsPerSecond = 20) =>
        Microsoft.Extensions.Options.Options.Create(new MusicEnricherOptions
        {
            SourceDirectory = "/s",
            DestinationDirectory = "/d",
            SpotifyApiRequestsPerSecond = requestsPerSecond,
            SpotifyApiMaxInlineRetryAfterSeconds = maxInlineSeconds
        });

    private static SpotifyClientCredentialsClient CreateCatalogClient(
        HttpMessageHandler handler,
        SpotifyRequestCoordinator coordinator,
        TimeProvider time,
        IOptions<MusicEnricherOptions> options) =>
        new(new HttpClient(handler), new MemoryCache(new MemoryCacheOptions()), options,
            NullLogger<SpotifyClientCredentialsClient>.Instance, time, coordinator);

    private static HttpResponseMessage Json(HttpStatusCode status, string body) => new(status)
    {
        Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json")
    };

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        while (!condition())
        {
            timeout.Token.ThrowIfCancellationRequested();
            await Task.Yield();
        }
    }

    private static async Task DriveClockUntilCompleteAsync(Task task, AdvancingTimeProvider clock)
    {
        for (var step = 0; step < 10_000 && !task.IsCompleted; step++)
        {
            clock.Advance(TimeSpan.FromSeconds(1));
            await Task.Yield();
        }
        Assert.True(task.IsCompleted, $"The fake-clock task did not complete within 10,000 deterministic scheduler turns ({task.Status}).");
    }

    private static void SeedConnectedSettings(MusicHoarderDbContext db)
    {
        db.SpotifySettings.Add(new SpotifySettings
        {
            OwnerUserId = MusicHoarder.Api.Auth.WellKnownUsers.OwnerId,
            ClientId = "test-client-id",
            ClientSecret = "test-client-secret",
            AccessToken = "test-access-token",
            RefreshToken = "test-refresh-token",
            TokenExpiresAtUtc = DateTime.UtcNow.AddHours(1),
            ConnectedAtUtc = DateTime.UtcNow.AddHours(-1),
        });
        db.SaveChanges();
    }

    private static SpotifyApiService CreateService(
        MusicHoarderDbContext db,
        HttpMessageHandler? apiHandler = null,
        HttpMessageHandler? oauthHandler = null,
        SpotifyRequestCoordinator? coordinator = null,
        TimeProvider? timeProvider = null,
        IOptions<MusicEnricherOptions>? enricherOptions = null)
    {
        var scopeFactory = new SpotifyScopeFactory(db);
        var oauthHttpClient = new HttpClient(oauthHandler ?? new FakeHttpHandler(HttpStatusCode.OK, "{}"));
        var oauthLogger = NullLogger<SpotifyOAuthService>.Instance;
        var oauthOpts = Microsoft.Extensions.Options.Options.Create(new SpotifyOptions());
        var ownerLookup = new TestOwnerLookupService();
        var oauthService = new SpotifyOAuthService(scopeFactory, oauthHttpClient, ownerLookup, oauthOpts, oauthLogger);

        var apiHttpClient = new HttpClient(apiHandler ?? new FakeHttpHandler(HttpStatusCode.OK, "{}"));
        var cache = new MemoryCache(new MemoryCacheOptions());
        var logger = NullLogger<SpotifyApiService>.Instance;
        var enricherOpts = enricherOptions ?? Microsoft.Extensions.Options.Options.Create(new MusicEnricherOptions
        {
            SourceDirectory = "/s",
            DestinationDirectory = "/d",
        });
        var time = timeProvider ?? TimeProvider.System;
        return new SpotifyApiService(scopeFactory, oauthService, apiHttpClient, cache, ownerLookup, enricherOpts, logger,
            coordinator ?? new SpotifyRequestCoordinator(enricherOpts, time), time, oauthOpts);
    }

    private sealed class FakeHttpHandler(
        HttpStatusCode statusCode,
        string responseBody,
        Action? onSend = null) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            onSend?.Invoke();
            return Task.FromResult(new HttpResponseMessage(statusCode)
            {
                Content = new StringContent(responseBody, System.Text.Encoding.UTF8, "application/json"),
            });
        }
    }

    private sealed class PlaylistResumeHandler : HttpMessageHandler
    {
        public List<string> ApiRequests { get; } = [];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var url = request.RequestUri!.ToString();
            ApiRequests.Add(url);
            var count = ApiRequests.Count;
            if (url.Contains("offset=50", StringComparison.Ordinal) && count == 2)
            {
                var limited = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
                limited.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromMilliseconds(100));
                limited.Content = new StringContent("{}");
                return Task.FromResult(limited);
            }
            var body = url.Contains("offset=50", StringComparison.Ordinal)
                ? """{"items":[{"id":"second","name":"Second","items":{"total":1}}],"next":null,"total":2}"""
                : """{"items":[{"id":"first","name":"First","items":{"total":1}}],"next":"https://api.spotify.com/v1/me/playlists?offset=50&limit=50","total":2}""";
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body) });
        }
    }

    private sealed class RequestCapturingHandler(
        HttpStatusCode statusCode,
        string responseBody) : HttpMessageHandler
    {
        public string? LastRequestUrl { get; private set; }
        public int SendCount { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            SendCount++;
            LastRequestUrl = request.RequestUri?.ToString();
            return Task.FromResult(new HttpResponseMessage(statusCode)
            {
                Content = new StringContent(responseBody, System.Text.Encoding.UTF8, "application/json"),
            });
        }
    }

    private sealed class ConnectionChangingHandler(Action changeConnection, string body) : HttpMessageHandler
    {
        private bool changed;
        public int SendCount { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            SendCount++;
            if (!changed)
            {
                changed = true;
                changeConnection();
            }
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json"),
            });
        }
    }

    private sealed class SequentialResponseHandler : HttpMessageHandler
    {
        private readonly Queue<(HttpStatusCode Status, string Body)> _responses;

        public SequentialResponseHandler(IEnumerable<(HttpStatusCode, string)> responses)
        {
            _responses = new Queue<(HttpStatusCode, string)>(responses);
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var (status, body) = _responses.Count > 0
                ? _responses.Dequeue()
                : (HttpStatusCode.OK, "{}");

            return Task.FromResult(new HttpResponseMessage(status)
            {
                Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json"),
            });
        }
    }

    private sealed class RateLimitHandler : HttpMessageHandler
    {
        private readonly Queue<(HttpStatusCode Status, string Body, TimeSpan RetryAfter)> _responses;

        public RateLimitHandler(IEnumerable<(HttpStatusCode, string, TimeSpan)> responses)
        {
            _responses = new Queue<(HttpStatusCode, string, TimeSpan)>(responses);
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var (status, body, retryAfter) = _responses.Count > 0
                ? _responses.Dequeue()
                : (HttpStatusCode.OK, "{}", TimeSpan.Zero);

            var response = new HttpResponseMessage(status)
            {
                Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json"),
            };

            if (status == HttpStatusCode.TooManyRequests && retryAfter > TimeSpan.Zero)
            {
                response.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(retryAfter);
            }

            return Task.FromResult(response);
        }
    }

    private sealed class CoordinatedSpotifyHandler(AdvancingTimeProvider clock) : HttpMessageHandler
    {
        private readonly object _gate = new();
        private readonly TaskCompletionSource<HttpResponseMessage> _firstApiResponse = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly List<RecordedApiRequest> _apiRequests = [];
        private readonly Dictionary<string, int> _apiAttemptsByPath = new(StringComparer.Ordinal);
        private int _tokenRequestCount;

        public bool GateFirstApiResponse { get; init; }
        public TaskCompletionSource FirstApiRequest { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Func<HttpRequestMessage, int, HttpResponseMessage>? ApiResponse { get; init; }
        public IReadOnlyList<RecordedApiRequest> ApiRequests { get { lock (_gate) return _apiRequests.ToArray(); } }
        public int TokenRequestCount => Volatile.Read(ref _tokenRequestCount);

        public void ReleaseFirstApiResponse(HttpStatusCode status, string body, TimeSpan retryAfter)
        {
            var response = Json(status, body);
            response.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(retryAfter);
            _firstApiResponse.TrySetResult(response);
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.Method == HttpMethod.Post)
            {
                Interlocked.Increment(ref _tokenRequestCount);
                return Json(HttpStatusCode.OK, "{\"access_token\":\"catalog-token\",\"token_type\":\"Bearer\",\"expires_in\":3600}");
            }

            int attempt;
            lock (_gate)
            {
                var path = request.RequestUri!.AbsolutePath;
                _apiAttemptsByPath.TryGetValue(path, out attempt);
                attempt++;
                _apiAttemptsByPath[path] = attempt;
            }
            var recorded = new RecordedApiRequest(request.RequestUri!.ToString(), clock.GetUtcNow(), HttpStatusCode.OK);
            lock (_gate) _apiRequests.Add(recorded);
            FirstApiRequest.TrySetResult();

            HttpResponseMessage response;
            if (GateFirstApiResponse && attempt == 1)
                response = await _firstApiResponse.Task.WaitAsync(cancellationToken);
            else if (ApiResponse is not null)
                response = ApiResponse(request, attempt);
            else if (request.RequestUri.AbsolutePath.EndsWith("/me/tracks", StringComparison.Ordinal))
                response = Json(HttpStatusCode.OK, "{\"total\":0,\"items\":[]}");
            else if (request.RequestUri.AbsolutePath.EndsWith("/me/playlists", StringComparison.Ordinal))
                response = Json(HttpStatusCode.OK, "{\"items\":[],\"next\":null}");
            else
                response = Json(HttpStatusCode.OK, "{\"id\":\"catalog-track\"}");

            recorded.Status = response.StatusCode;
            return response;
        }
    }

    private sealed class PlaylistGateHandler : HttpMessageHandler
    {
        private readonly TaskCompletionSource _releaseFirstPage = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _requestCount;
        public TaskCompletionSource FirstPageEntered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int ApiRequests => Volatile.Read(ref _requestCount);
        public void ReleaseFirstPage() => _releaseFirstPage.TrySetResult();

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var count = Interlocked.Increment(ref _requestCount);
            if (count == 1)
            {
                FirstPageEntered.TrySetResult();
                await _releaseFirstPage.Task.WaitAsync(cancellationToken);
                return Json(HttpStatusCode.OK, """{"items":[{"id":"first","name":"First","items":{"total":1}}],"next":"https://api.spotify.com/v1/me/playlists?offset=50&limit=50","total":2}""");
            }
            return Json(HttpStatusCode.OK, """{"items":[{"id":"second","name":"Second","items":{"total":1}}],"next":null,"total":2}""");
        }
    }

    private sealed class AccountSwitchPaginationHandler(Action switchAccount) : HttpMessageHandler
    {
        private int _requestCount;
        public int ApiRequests => Volatile.Read(ref _requestCount);

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var count = Interlocked.Increment(ref _requestCount);
            if (count == 1)
                return Task.FromResult(Json(HttpStatusCode.OK, """{"items":[{"id":"old-prefix","name":"Old","items":{"total":1}}],"next":"https://api.spotify.com/v1/me/playlists?offset=50&limit=50","total":2}"""));
            if (count == 2)
            {
                switchAccount();
                return Task.FromResult(Json(HttpStatusCode.OK, """{"items":[{"id":"old-tail","name":"Old tail","items":{"total":1}}],"next":null,"total":2}"""));
            }
            return Task.FromResult(Json(HttpStatusCode.OK, """{"items":[{"id":"new-account","name":"New","items":{"total":1}}],"next":null,"total":1}"""));
        }
    }

    private sealed class OverflowPlaylistHandler : HttpMessageHandler
    {
        private int _firstPageRequests;
        private int _tailOnlyRecoveries;
        private int _rateLimitAttempts;
        private int _requestCount;
        public int FirstPageRequests => Volatile.Read(ref _firstPageRequests);
        public int TailOnlyRecoveries => Volatile.Read(ref _tailOnlyRecoveries);
        public int RateLimitAttempts => Volatile.Read(ref _rateLimitAttempts);
        public int RequestCount => Volatile.Read(ref _requestCount);

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _requestCount);
            var url = request.RequestUri!.ToString();
            var first = url.Contains("?limit=50", StringComparison.Ordinal);
            if (first)
            {
                Interlocked.Increment(ref _firstPageRequests);
                if (FirstPageRequests > 1)
                    return Task.FromResult(Json(HttpStatusCode.OK, """{"items":[{"id":"restarted-from-first-page","name":"Restarted","items":{"total":1}}],"next":null,"total":1}"""));
                var items = string.Join(',', Enumerable.Range(0, 5_000).Select(index =>
                    $"{{\"id\":\"p{index}\",\"name\":\"Playlist {index}\",\"items\":{{\"total\":1}}}}"));
                return Task.FromResult(Json(HttpStatusCode.OK,
                    $"{{\"items\":[{items}],\"next\":\"https://api.spotify.com/v1/me/playlists?offset=50&limit=50\",\"total\":5050}}"));
            }
            var offset = int.Parse(System.Text.RegularExpressions.Regex.Match(url, @"offset=(\d+)").Groups[1].Value);
            if (offset == 100 && FirstPageRequests == 1)
            {
                Interlocked.Increment(ref _rateLimitAttempts);
                var limited = Json(HttpStatusCode.TooManyRequests, "{}");
                limited.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromSeconds(1));
                return Task.FromResult(limited);
            }
            if (offset > 50 && FirstPageRequests == 1) Interlocked.Increment(ref _tailOnlyRecoveries);
            return Task.FromResult(Page(offset, offset + 50));
        }

        private static HttpResponseMessage Page(int start, int next)
        {
            var items = string.Join(',', Enumerable.Range(start, 50).Select(index =>
                $"{{\"id\":\"p{index}\",\"name\":\"Playlist {index}\",\"items\":{{\"total\":1}}}}"));
            return Json(HttpStatusCode.OK,
                $"{{\"items\":[{items}],\"next\":\"https://api.spotify.com/v1/me/playlists?offset={next}&limit=50\",\"total\":5100}}");
        }
    }

    private sealed class RecordedApiRequest(string url, DateTimeOffset at, HttpStatusCode status)
    {
        public string Url { get; } = url;
        public DateTimeOffset At { get; } = at;
        public HttpStatusCode Status { get; set; } = status;
    }

    /// <summary>Advances clock time and fires registered timers deterministically for Task.Delay.</summary>
    private sealed class AdvancingTimeProvider(DateTimeOffset now) : TimeProvider
    {
        private readonly object _gate = new();
        private readonly HashSet<AdvancingTimer> _timers = [];
        private DateTimeOffset _now = now;

        public override DateTimeOffset GetUtcNow() { lock (_gate) return _now; }

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var timer = new AdvancingTimer(this, callback, state);
            timer.Change(dueTime, period);
            return timer;
        }

        public int PendingTimerCount { get { lock (_gate) return _timers.Count(timer => timer.DueAt is not null); } }

        public async Task WaitForTimerAsync() => await WaitUntilAsync(() => PendingTimerCount > 0);

        public void Advance(TimeSpan by)
        {
            AdvancingTimer[] due;
            lock (_gate)
            {
                _now += by;
                due = _timers.Where(timer => timer.DueAt is { } dueAt && dueAt <= _now).ToArray();
                foreach (var timer in due)
                    timer.RescheduleAfterFire(_now);
            }
            foreach (var timer in due)
                timer.Fire();
        }

        private bool Change(AdvancingTimer timer, TimeSpan dueTime, TimeSpan period)
        {
            lock (_gate)
            {
                if (timer.IsDisposed) return false;
                timer.Period = period;
                timer.DueAt = dueTime == Timeout.InfiniteTimeSpan ? null : _now + (dueTime < TimeSpan.Zero ? TimeSpan.Zero : dueTime);
                _timers.Add(timer);
                return true;
            }
        }

        private void Remove(AdvancingTimer timer)
        {
            lock (_gate) _timers.Remove(timer);
        }

        private sealed class AdvancingTimer(AdvancingTimeProvider owner, TimerCallback callback, object? state) : ITimer
        {
            public DateTimeOffset? DueAt { get; set; }
            public TimeSpan Period { get; set; }
            public bool IsDisposed { get; private set; }
            public bool Change(TimeSpan dueTime, TimeSpan period) => owner.Change(this, dueTime, period);
            public void Dispose() { IsDisposed = true; owner.Remove(this); }
            public ValueTask DisposeAsync() { Dispose(); return ValueTask.CompletedTask; }
            public void Fire() { if (!IsDisposed) callback(state); }
            public void RescheduleAfterFire(DateTimeOffset now) => DueAt = Period == Timeout.InfiniteTimeSpan || Period <= TimeSpan.Zero ? null : now + Period;
        }
    }

    private sealed class SpotifyScopeFactory(MusicHoarderDbContext db) : IServiceScopeFactory
    {
        public IServiceScope CreateScope() => new SimpleScope(new SimpleServiceProvider(db));
    }

    private sealed class SimpleScope(IServiceProvider provider) : IServiceScope
    {
        public IServiceProvider ServiceProvider { get; } = provider;
        public void Dispose() { }
    }

    private sealed class SimpleServiceProvider(MusicHoarderDbContext db) : IServiceProvider
    {
        public object? GetService(Type serviceType)
        {
            if (serviceType == typeof(MusicHoarderDbContext)) return db;
            return null;
        }
    }
}
