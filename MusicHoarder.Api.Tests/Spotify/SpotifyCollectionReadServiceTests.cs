using MusicHoarder.Api.Spotify;
using MusicHoarder.Api.Tests.Playback;

namespace MusicHoarder.Api.Tests.Spotify;

public class SpotifyCollectionReadServiceTests
{
    [Fact]
    public async Task HealthIsOwnerScopedAndRetainsEligibleWorkWithoutUpstreamCalls()
    {
        var clock = new ManualTimeProvider(new DateTimeOffset(2026, 11, 26, 12, 0, 0, TimeSpan.Zero));
        var api = new PageApi
        {
            AccountRevision = "account-a",
            PlaylistPage = (offset, _) => offset == 0
                ? Task.FromResult(Page(100, offset, "first"))
                : Task.FromException<SpotifyPlaylistTracksResponse>(new SpotifyRateLimitException(TimeSpan.FromMinutes(3)))
        };
        var reader = new SpotifyCollectionReadService(api, clock);
        var owner = Guid.NewGuid();
        var otherOwner = Guid.NewGuid();

        await reader.ReadPlaylistAsync(owner, "p");
        var callsAfterRead = (api.VersionCalls, api.TrackCalls);

        var ownerHealth = reader.GetHealth(owner, api.AccountRevision);
        var otherHealth = reader.GetHealth(otherOwner, api.AccountRevision);
        Assert.Equal(1, ownerHealth.DeferredReads);
        Assert.Equal(clock.GetUtcNow() + TimeSpan.FromMinutes(3), ownerHealth.NextEligibleAt);
        Assert.Equal(0, otherHealth.DeferredReads);
        Assert.Null(otherHealth.NextEligibleAt);
        Assert.Equal(callsAfterRead, (api.VersionCalls, api.TrackCalls));

        clock.Advance(TimeSpan.FromMinutes(3));
        var eligibleHealth = reader.GetHealth(owner, api.AccountRevision);
        Assert.Equal(1, eligibleHealth.DeferredReads);
        Assert.Equal(clock.GetUtcNow(), eligibleHealth.NextEligibleAt);
        Assert.Equal(callsAfterRead, (api.VersionCalls, api.TrackCalls));
        api.AccountRevision = "account-b";
        Assert.Equal(0, reader.GetHealth(owner, api.AccountRevision).DeferredReads);
        Assert.Null(reader.GetHealth(owner, api.AccountRevision).NextEligibleAt);
        Assert.Equal(0, reader.GetHealth(owner, null).DeferredReads);
        Assert.Equal(callsAfterRead, (api.VersionCalls, api.TrackCalls));
    }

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
    public async Task EmptyCollectionCompletesAfterValidation()
    {
        var api = new PageApi();
        api.PlaylistPage = (_, _) => Task.FromResult(Page(0, 0, "empty"));
        var reader = new SpotifyCollectionReadService(api, TimeProvider.System);

        var result = await reader.ReadPlaylistAsync(Guid.NewGuid(), "p");

        Assert.True(result.IsComplete);
        Assert.Empty(result.Items);
    }

    [Fact]
    public async Task UnexpectedEmptyPageDoesNotComplete()
    {
        var api = new PageApi { PlaylistPage = (_, _) => Task.FromResult(new SpotifyPlaylistTracksResponse(100, 0, 50, [])) };
        var result = await new SpotifyCollectionReadService(api, TimeProvider.System).ReadPlaylistAsync(Guid.NewGuid(), "p");
        Assert.False(result.IsComplete);
    }

    [Fact]
    public async Task LargeCollectionRestartsDroppedPrefixInsteadOfPublishingOnlyTail()
    {
        var clock = new ManualTimeProvider(DateTimeOffset.UtcNow);
        var limited = true;
        var api = new PageApi();
        api.PlaylistPage = (offset, _) => limited && offset == 5050
            ? Task.FromException<SpotifyPlaylistTracksResponse>(new SpotifyRateLimitException(TimeSpan.FromHours(10)))
            : Task.FromResult(Page(6000, offset, "page-" + offset));
        var reader = new SpotifyCollectionReadService(api, clock);
        var owner = Guid.NewGuid();
        Assert.False((await reader.ReadPlaylistAsync(owner, "p")).IsComplete);
        limited = false;
        clock.Advance(TimeSpan.FromHours(10));
        var result = await reader.ReadPlaylistAsync(owner, "p");
        Assert.True(result.IsComplete);
        Assert.Equal(6000, result.Items.Count);
        Assert.Equal("page-0-0", result.Items[0].SpotifyId);
    }

    [Fact]
    public async Task ClosingVersionRateLimitResumesValidationWithoutReadingPastEnd()
    {
        var clock = new ManualTimeProvider(DateTimeOffset.UtcNow);
        var api = new PageApi();
        api.VersionRead = () => api.VersionCalls == 2
            ? Task.FromException<SpotifyPlaylistLookupResult>(new SpotifyRateLimitException(TimeSpan.FromHours(10)))
            : Task.FromResult(api.Lookup("p"));
        var reader = new SpotifyCollectionReadService(api, clock);
        var owner = Guid.NewGuid();
        Assert.False((await reader.ReadPlaylistAsync(owner, "p")).IsComplete);
        clock.Advance(TimeSpan.FromHours(10));
        var result = await reader.ReadPlaylistAsync(owner, "p");
        Assert.True(result.IsComplete);
        Assert.Single(result.Items);
        Assert.Equal(1, api.TrackCalls);
    }

    [Fact]
    public async Task LongCooldownRetainsPrefixForDelayedSweep()
    {
        var clock = new ManualTimeProvider(DateTimeOffset.UtcNow);
        var api = new PageApi();
        api.PlaylistPage = (offset, _) => offset == 0
            ? Task.FromResult(Page(100, offset, "first"))
            : Task.FromException<SpotifyPlaylistTracksResponse>(new SpotifyRateLimitException(TimeSpan.FromHours(10)));
        var reader = new SpotifyCollectionReadService(api, clock);
        var owner = Guid.NewGuid();
        await reader.ReadPlaylistAsync(owner, "p");
        clock.Advance(TimeSpan.FromHours(12));
        api.PlaylistPage = (offset, _) => Task.FromResult(Page(100, offset, "resumed"));
        var result = await reader.ReadPlaylistAsync(owner, "p");
        Assert.True(result.IsComplete);
        Assert.Equal("first-0", result.Items[0].SpotifyId);
        Assert.Equal([0, 50, 50], api.TrackOffsets);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(75)]
    public async Task LikedClosingRateLimitResumesValidation(int total)
    {
        var clock = new ManualTimeProvider(DateTimeOffset.UtcNow);
        var api = new PageApi { LikedTotal = total };
        var closingCall = total == 0 ? 2 : 3;
        api.LikedFailure = () => api.LikedCalls == closingCall
            ? new SpotifyRateLimitException(TimeSpan.FromHours(10)) : null;
        var reader = new SpotifyCollectionReadService(api, clock);
        var owner = Guid.NewGuid();
        Assert.False((await reader.ReadLikedSongsAsync(owner)).IsComplete);
        clock.Advance(TimeSpan.FromHours(10));
        var result = await reader.ReadLikedSongsAsync(owner);
        Assert.True(result.IsComplete);
        Assert.Equal(total, result.Items.Count);
        Assert.Equal(total == 0 ? new[] { 0, 0, 0, 0 } : new[] { 0, 50, 0, 0, 0 }, api.LikedOffsets);
    }

    [Fact]
    public async Task CancelledWaitersAndRepeatedGateHandoffsNeverOverlapReads()
    {
        var api = new PageApi();
        var active = 0;
        var peak = 0;
        api.VersionRead = async () =>
        {
            var count = Interlocked.Increment(ref active);
            peak = Math.Max(peak, count);
            await Task.Yield();
            Interlocked.Decrement(ref active);
            return api.Lookup("p");
        };
        var reader = new SpotifyCollectionReadService(api, TimeProvider.System);
        var owner = Guid.NewGuid();
        for (var round = 0; round < 10; round++)
        {
            using var cancelled = new CancellationTokenSource();
            var reads = Enumerable.Range(0, 20).Select(async index =>
            {
                try { await reader.ReadPlaylistAsync(owner, "p", index % 2 == 0 ? cancelled.Token : CancellationToken.None); }
                catch (OperationCanceledException) when (index % 2 == 0) { }
            }).ToArray();
            cancelled.Cancel();
            await Task.WhenAll(reads);
        }
        Assert.Equal(1, peak);
        Assert.True((await reader.ReadPlaylistAsync(owner, "p")).IsComplete);
        Assert.Equal(1, api.TrackCalls);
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
    public async Task AccountRevisionChangeDoesNotResumeDeferredPagesFromPreviousAccount()
    {
        var clock = new ManualTimeProvider(new DateTimeOffset(2026, 11, 26, 12, 0, 0, TimeSpan.Zero));
        var api = new PageApi
        {
            PlaylistPage = (offset, _) => offset == 0
                ? Task.FromResult(Page(100, offset, "account-a"))
                : Task.FromException<SpotifyPlaylistTracksResponse>(new SpotifyRateLimitException(TimeSpan.FromMinutes(1)))
        };
        var reader = new SpotifyCollectionReadService(api, clock);
        var owner = Guid.NewGuid();

        var deferred = await reader.ReadPlaylistAsync(owner, "p");
        api.AccountRevision = "account-b";
        api.PlaylistPage = (offset, _) => Task.FromResult(Page(100, offset, "account-b"));
        var resumed = await reader.ReadPlaylistAsync(owner, "p");

        Assert.False(deferred.IsComplete);
        Assert.True(resumed.IsComplete);
        Assert.Equal("account-b-0", resumed.Items[0].SpotifyId);
        Assert.Equal([0, 50, 0, 50], api.TrackOffsets);
        Assert.Equal(0, reader.GetHealth(owner, "account-b").DeferredReads);
    }

    [Fact]
    public async Task AccountChangeWhileSecondPageIsPendingDiscardsTheWholeSnapshot()
    {
        var api = new PageApi();
        var pageStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releasePage = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        api.PlaylistPage = async (offset, _) =>
        {
            if (offset == 50)
            {
                pageStarted.SetResult();
                await releasePage.Task;
            }
            return Page(100, offset, "account-a");
        };
        var reader = new SpotifyCollectionReadService(api, TimeProvider.System);

        var read = reader.ReadPlaylistAsync(Guid.NewGuid(), "p");
        await pageStarted.Task;
        api.AccountRevision = "account-b";
        releasePage.SetResult();
        var snapshot = await read;

        Assert.False(snapshot.IsComplete);
        Assert.Empty(snapshot.Items);
        Assert.Equal("account-a", snapshot.AccountRevision);
    }

    [Fact]
    public async Task AccountChangeWhileClosingVersionCheckIsPendingDiscardsSnapshot()
    {
        var api = new PageApi();
        var finalCheckStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseCheck = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        api.VersionRead = async () =>
        {
            if (api.VersionCalls == 2)
            {
                finalCheckStarted.SetResult();
                await releaseCheck.Task;
            }
            return api.Lookup("p");
        };
        var reader = new SpotifyCollectionReadService(api, TimeProvider.System);

        var read = reader.ReadPlaylistAsync(Guid.NewGuid(), "p");
        await finalCheckStarted.Task;
        api.AccountRevision = "account-b";
        releaseCheck.SetResult();
        var snapshot = await read;

        Assert.False(snapshot.IsComplete);
        Assert.Empty(snapshot.Items);
        Assert.Equal("account-a", snapshot.AccountRevision);
    }

    [Fact]
    public async Task AccountChangeDuringKnownSnapshotValidationDoesNotReturnUnchanged()
    {
        var api = new PageApi();
        var versionStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseVersion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        api.VersionRead = async () =>
        {
            versionStarted.SetResult();
            await releaseVersion.Task;
            return api.Lookup("p");
        };
        var reader = new SpotifyCollectionReadService(api, TimeProvider.System);
        var fingerprint = SpotifyCollectionReadService.SnapshotFingerprint("account-a", api.Version);

        var read = reader.ReadPlaylistAsync(Guid.NewGuid(), "p", fingerprint);
        await versionStarted.Task;
        api.AccountRevision = "account-b";
        releaseVersion.SetResult();
        var snapshot = await read;

        Assert.False(snapshot.IsUnchanged);
        Assert.False(snapshot.IsComplete);
        Assert.Empty(snapshot.Items);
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
        public List<int> LikedOffsets { get; } = [];
        public Func<Exception?>? LikedFailure { get; set; }
        public int LikedTotal { get; set; }
        public string? AccountRevision { get; set; } = "account-a";
        public int VersionCalls { get; private set; }
        public Func<Task<SpotifyPlaylistLookupResult>>? VersionRead { get; set; }
        public SpotifyPlaylistLookupResult Lookup(string id) => new(true, new SpotifyPlaylistItem(id, "playlist", null, null, 100, null, Version), false, null);
        public string Version { get; set; } = "v1";
        public Func<int, CancellationToken, Task<SpotifyPlaylistTracksResponse>> PlaylistPage { get; set; } = (_, _) => Task.FromResult(Page(1, 0, "default"));
        public Task<string?> GetAccountRevisionAsync(CancellationToken ct = default) => Task.FromResult(AccountRevision);
        public Task<SpotifyLikedSongsResponse> GetLikedSongsAsync(int offset = 0, int limit = 50, CancellationToken ct = default)
        {
            LikedCalls++;
            LikedOffsets.Add(offset);
            if (LikedFailure?.Invoke() is { } failure) return Task.FromException<SpotifyLikedSongsResponse>(failure);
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
        public Task<SpotifyPlaylistLookupResult> GetPlaylistAsync(string playlistId, CancellationToken ct = default)
        {
            VersionCalls++;
            return VersionRead?.Invoke() ?? Task.FromResult(Lookup(playlistId));
        }
    }
}
