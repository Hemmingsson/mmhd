using MusicHoarder.Api.Spotify;
using MusicHoarder.Api.Tests.Playback;

namespace MusicHoarder.Api.Tests.Spotify;

public class SpotifyCollectionReadServiceTests
{
    [Fact]
    public async Task RateLimitRetainsCompletedPagesAndResumesWhenEligible()
    {
        var clock = new ManualTimeProvider(new DateTimeOffset(2026, 11, 26, 12, 0, 0, TimeSpan.Zero));
        var api = new PageApi();
        api.PlaylistPage = (offset, _) => offset == 0
            ? Task.FromResult(Page(100, offset, "first"))
            : Task.FromException<SpotifyPlaylistTracksResponse>(new SpotifyRateLimitException(TimeSpan.FromMinutes(3)));
        var reader = new SpotifyCollectionReadService(api, clock);

        var first = await reader.ReadPlaylistAsync(Guid.Parse("00000000-0000-0000-0000-000000000001"), "p");
        Assert.False(first.IsComplete);
        Assert.Equal(50, first.Items.Count);
        Assert.Equal("first-0", first.Items[0].SpotifyId);

        var beforeCooldown = await reader.ReadPlaylistAsync(Guid.Parse("00000000-0000-0000-0000-000000000001"), "p");
        Assert.False(beforeCooldown.IsComplete);
        Assert.Equal(2, api.TrackCalls);

        api.PlaylistPage = (offset, _) => Task.FromResult(offset == 0
            ? Page(100, offset, "first")
            : Page(100, offset, "second"));
        clock.Advance(TimeSpan.FromMinutes(3));
        var recovered = await reader.ReadPlaylistAsync(Guid.Parse("00000000-0000-0000-0000-000000000001"), "p");

        Assert.True(recovered.IsComplete);
        Assert.Equal(100, recovered.Items.Count);
        Assert.Equal("first-0", recovered.Items[0].SpotifyId);
        Assert.Equal("second-49", recovered.Items[^1].SpotifyId);
        Assert.Equal(3, api.TrackCalls);
    }

    [Fact]
    public async Task PlaylistVersionChangeDiscardsPartialPagesBeforeResume()
    {
        var clock = new ManualTimeProvider(new DateTimeOffset(2026, 11, 26, 12, 0, 0, TimeSpan.Zero));
        var api = new PageApi();
        api.PlaylistPage = (offset, _) => offset == 0
            ? Task.FromResult(Page(100, 0, "old"))
            : Task.FromException<SpotifyPlaylistTracksResponse>(new SpotifyRateLimitException(TimeSpan.FromMinutes(1)));
        var reader = new SpotifyCollectionReadService(api, clock);
        var owner = Guid.NewGuid();
        await reader.ReadPlaylistAsync(owner, "p");
        api.Version = "v2";
        api.PlaylistPage = (offset, _) => Task.FromResult(Page(50, offset, "new"));
        clock.Advance(TimeSpan.FromMinutes(1));

        var resumed = await reader.ReadPlaylistAsync(owner, "p");

        Assert.True(resumed.IsComplete);
        Assert.Equal(50, resumed.Items.Count);
        Assert.Equal("new-0", resumed.Items[0].SpotifyId);
        Assert.Equal(3, api.TrackCalls);
    }

    [Fact]
    public async Task EmptyPageNeverCompletesOrReplacesACollection()
    {
        var api = new PageApi();
        api.PlaylistPage = (_, _) => Task.FromResult(Page(0, 0, "empty"));
        var reader = new SpotifyCollectionReadService(api, TimeProvider.System);

        var result = await reader.ReadPlaylistAsync(Guid.NewGuid(), "p");

        Assert.False(result.IsComplete);
        Assert.Empty(result.Items);
    }

    [Fact]
    public async Task ConcurrentReadersShareOnePlaylistReadAndCompletedSnapshot()
    {
        var api = new PageApi();
        var reader = new SpotifyCollectionReadService(api, TimeProvider.System);
        var owner = Guid.NewGuid();
        var first = reader.ReadPlaylistAsync(owner, "p");
        var second = reader.ReadPlaylistAsync(owner, "p");

        await Task.WhenAll(first, second);

        Assert.Equal(1, api.TrackCalls);
    }

    [Fact]
    public async Task DifferentOwnersDoNotShareSnapshots()
    {
        var api = new PageApi();
        var reader = new SpotifyCollectionReadService(api, TimeProvider.System);
        await reader.ReadPlaylistAsync(Guid.NewGuid(), "p");
        await reader.ReadPlaylistAsync(Guid.NewGuid(), "p");

        Assert.Equal(2, api.TrackCalls);
    }

    [Fact]
    public async Task PlaylistVersionChangeInvalidatesCompletedSnapshot()
    {
        var api = new PageApi();
        var reader = new SpotifyCollectionReadService(api, TimeProvider.System);
        var owner = Guid.NewGuid();
        var first = await reader.ReadPlaylistAsync(owner, "p");
        api.Version = "v2";
        api.PlaylistPage = (offset, _) => Task.FromResult(Page(50, offset, "changed"));
        var changed = await reader.ReadPlaylistAsync(owner, "p");

        Assert.True(first.IsComplete);
        Assert.Equal("v2", changed.SnapshotId);
        Assert.Equal("changed-0", changed.Items[0].SpotifyId);
        Assert.Equal(2, api.TrackCalls);
    }

    [Fact]
    public async Task SamePlaylistVersionReusesCompleteTracklist()
    {
        var api = new PageApi();
        var reader = new SpotifyCollectionReadService(api, TimeProvider.System);
        var owner = Guid.NewGuid();
        var first = await reader.ReadPlaylistAsync(owner, "p");
        var second = await reader.ReadPlaylistAsync(owner, "p");

        Assert.True(first.IsComplete && second.IsComplete);
        Assert.Equal(1, api.TrackCalls);
    }

    [Fact]
    public async Task AccountRevisionChangeDoesNotReusePreviousAccountSnapshot()
    {
        var api = new PageApi();
        var reader = new SpotifyCollectionReadService(api, TimeProvider.System);
        var owner = Guid.NewGuid();
        await reader.ReadPlaylistAsync(owner, "p");
        api.AccountRevision = "reconnected-account";
        await reader.ReadPlaylistAsync(owner, "p");

        Assert.Equal(2, api.TrackCalls);
    }

    [Fact]
    public async Task CancelledCallerDoesNotPoisonConcurrentReaderForSameCollection()
    {
        var api = new PageApi();
        var firstCallStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        api.PlaylistPage = async (offset, ct) =>
        {
            if (api.TrackCalls == 1)
            {
                firstCallStarted.SetResult();
                await Task.Delay(Timeout.InfiniteTimeSpan, ct);
            }
            return Page(1, offset, "survivor");
        };
        var reader = new SpotifyCollectionReadService(api, TimeProvider.System);
        var owner = Guid.NewGuid();
        using var cancellation = new CancellationTokenSource();
        var cancelled = reader.ReadPlaylistAsync(owner, "p", cancellation.Token);
        await firstCallStarted.Task;
        var survivor = reader.ReadPlaylistAsync(owner, "p");
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => cancelled);
        var snapshot = await survivor;

        Assert.True(snapshot.IsComplete);
        Assert.Equal("survivor-0", snapshot.Items[0].SpotifyId);
        Assert.Equal(2, api.TrackCalls);
    }

    [Fact]
    public async Task LikedSongsFastPollReadsOnlyItsPageLimit()
    {
        var api = new PageApi { LikedTotal = 125 };
        var reader = new SpotifyCollectionReadService(api, TimeProvider.System);
        var snapshot = await reader.ReadLikedSongsPageAsync(Guid.NewGuid(), maxPages: 2);

        Assert.False(snapshot.IsComplete);
        Assert.Equal(100, snapshot.Items.Count);
        Assert.Equal(2, api.LikedCalls);
    }

    [Fact]
    public async Task OffsetAdvancesByRemotePageLimitWhenUnavailableTracksAreOmitted()
    {
        var api = new PageApi();
        api.PlaylistPage = (offset, _) => offset == 0
            ? Task.FromResult(new SpotifyPlaylistTracksResponse(100, 0, 50, [Track("visible-0")]))
            : Task.FromResult(Page(100, offset, "rest"));
        var reader = new SpotifyCollectionReadService(api, TimeProvider.System);

        var snapshot = await reader.ReadPlaylistAsync(Guid.NewGuid(), "p");

        Assert.True(snapshot.IsComplete);
        Assert.Equal(100, snapshot.Total);
        Assert.Equal([0, 50], api.TrackOffsets);
        Assert.Equal(51, snapshot.Items.Count);
    }

    private static SpotifyPlaylistTracksResponse Page(int total, int offset, string prefix) =>
        new(total, offset, 50, Enumerable.Range(0, Math.Min(50, total - offset))
            .Select(index => prefix + "-" + index).Select(Track).ToArray());

    private static SpotifyTrackItem Track(string id) =>
        new(id, id, "artist", "album", null, 100, default);

    private sealed class PageApi : ISpotifyApiService
    {
        public int TrackCalls { get; private set; }
        public List<int> TrackOffsets { get; } = [];
        public int LikedCalls { get; private set; }
        public int LikedTotal { get; set; }
        public string? AccountRevision { get; set; }
        public string Version { get; set; } = "v1";
        public Func<int, CancellationToken, Task<SpotifyPlaylistTracksResponse>> PlaylistPage { get; set; } = (_, _) => Task.FromResult(Page(1, 0, "default"));
        public Task<string?> GetAccountRevisionAsync(CancellationToken ct = default) => Task.FromResult(AccountRevision);
        public Task<SpotifyLikedSongsResponse> GetLikedSongsAsync(int offset = 0, int limit = 50, CancellationToken ct = default)
        {
            LikedCalls++;
            return Task.FromResult(new SpotifyLikedSongsResponse(LikedTotal, offset, limit,
                Enumerable.Range(offset, Math.Min(limit, Math.Max(0, LikedTotal - offset)))
                    .Select(id => new SpotifyTrackItem("liked-" + id, "title", "artist", "album", null, 10, default)).ToArray()));
        }
        public Task<SpotifyPlaylistsResponse> GetPlaylistsAsync(CancellationToken ct = default) => Task.FromResult(new SpotifyPlaylistsResponse([]));
        public Task<SpotifyPlaylistTracksResponse> GetPlaylistTracksAsync(string playlistId, int offset = 0, int limit = 50, CancellationToken ct = default)
        {
            TrackCalls++;
            TrackOffsets.Add(offset);
            return PlaylistPage(offset, ct);
        }
        public Task<SpotifyPlaylistLookupResult> GetPlaylistAsync(string playlistId, CancellationToken ct = default) =>
            Task.FromResult(new SpotifyPlaylistLookupResult(true, new SpotifyPlaylistItem(playlistId, "playlist", null, null, 100, null, Version), false, null));
    }
}
