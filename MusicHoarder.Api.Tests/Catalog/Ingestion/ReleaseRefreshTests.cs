using MusicHoarder.Api.Persistence;
using MusicHoarder.Api.Catalog.Backfill;
using System.Diagnostics.Metrics;
using Microsoft.AspNetCore.Http.HttpResults;
using MusicHoarder.Api.Catalog;
using MusicHoarder.Api.Endpoints;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using MusicHoarder.Api.Catalog.Ingestion;
using MusicHoarder.Api.Catalog.Query;
using MusicHoarder.Api.Discogs;
using MusicHoarder.Api.Tests.Discogs;

namespace MusicHoarder.Api.Tests.Catalog.Ingestion;

public class ReleaseRefreshTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReleaseSurvivesFailedRefresh(bool budgetExpires)
    {
        var retry = new StubDiscogsHandler();
        retry.Enqueue(_ => throw new TaskCanceledException("Provider timed out"));
        using var fixture = new Fixture(budgetExpires ? new WaitingHandler(null) : retry);
        var original = await fixture.SeedStaleAsync();
        var result = await CatalogEndpoints.GetReleaseWithBudget(original.Id, fixture.Query, fixture.Fetcher,
            default, TimeSpan.FromMilliseconds(budgetExpires ? 50 : 5000));
        var stale = Assert.IsType<Ok<CatalogReleaseDetailDto>>(result).Value!;
        Assert.Equal("Failed", stale.FetchState);
        Assert.Equal(original.FetchedAtUtc, stale.FetchedAtUtc);
        Assert.NotEmpty(original.Tracklist);
        Assert.NotEmpty(original.ExtraArtists);
        Assert.Equal(original.Tracklist.Select(t => t.Title), stale.Tracklist.Select(t => t.Title));
        Assert.Equal(original.ExtraArtists, stale.ExtraArtists);

        if (budgetExpires) return;
        fixture.QueueSuccess(retry);
        result = await CatalogEndpoints.GetRelease(original.Id, fixture.Query, fixture.Fetcher, default);
        var recovered = Assert.IsType<Ok<CatalogReleaseDetailDto>>(result).Value!;
        Assert.Equal("Fetched", recovered.FetchState);
        Assert.Equal(fixture.Clock.Now.UtcDateTime, recovered.FetchedAtUtc);
    }

    [Fact]
    public async Task CallerCancellationDuringFetchPreservesState()
    {
        using var caller = new CancellationTokenSource();
        using var fixture = new Fixture(new WaitingHandler(caller));
        var original = await fixture.SeedStaleAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            CatalogEndpoints.GetRelease(original.Id, fixture.Query, fixture.Fetcher, caller.Token));
        Assert.Equal("Fetched", (await fixture.Query.GetReleaseAsync(original.Id))!.FetchState);
    }

    [Fact]
    public async Task RateLimitedBackfillResumesTheFailedRelease()
    {
        var handler = new StubDiscogsHandler();
        handler.Enqueue(System.Net.HttpStatusCode.TooManyRequests);
        using var fixture = new Fixture(handler);
        var original = await fixture.SeedStaleAsync();
        var owner = Guid.NewGuid();
        var service = new CatalogBackfillService(fixture.Db, null!, fixture.Fetcher, null!, fixture.Client);
        var run = await service.StartAsync(owner, CatalogBackfillKind.CatalogResources, false, "test");
        Assert.Equal("Paused", (await service.RunBatchAsync(owner, run.Id, 1)).Status);
        Assert.Equal("Failed", (await fixture.Query.GetReleaseAsync(original.Id))!.FetchState);

        fixture.QueueSuccess(handler);
        Assert.Equal(1, (await service.RunBatchAsync(owner, run.Id, 1)).Processed);
        Assert.Equal("Fetched", (await fixture.Query.GetReleaseAsync(original.Id))!.FetchState);
    }

    private sealed class Fixture : IDisposable
    {
        public MusicHoarderDbContext Db { get; } = CatalogIngestionTestKit.NewContext();
        public CatalogIngestionTestKit.FixedTimeProvider Clock { get; } = CatalogIngestionTestKit.Clock(DateTimeOffset.UtcNow.AddDays(-31));
        public DiscogsClient Client { get; }
        public CatalogFetcher Fetcher { get; }
        public CatalogQueryService Query { get; }
        private readonly CatalogIngestor ingestor;
        private readonly HttpClient http;
        private readonly MemoryCache cache = new(new MemoryCacheOptions());
        private readonly ServiceProvider services = new ServiceCollection().AddMetrics().BuildServiceProvider();
        private readonly DiscogsDocument<DiscogsRelease> document =
            CatalogIngestionTestKit.Document<DiscogsRelease>("release-249504-vinyl-single.json");

        public Fixture(HttpMessageHandler handler)
        {
            var options = CatalogIngestionTestKit.Monitor(CatalogIngestionTestKit.Options(o =>
            {
                o.MaxRetries = 0;
                o.CacheMinutes = 0;
            }));
            http = new HttpClient(handler);
            ingestor = new CatalogIngestor(Db, Clock, options);
            Query = new CatalogQueryService(Db);
            Client = new DiscogsClient(http, options, cache, new DiscogsMetrics(services.GetRequiredService<IMeterFactory>()),
                TimeProvider.System, NullLogger<DiscogsClient>.Instance);
            Fetcher = new CatalogFetcher(Client, ingestor, Db, Clock, options, NullLogger<CatalogFetcher>.Instance);
        }

        public async Task<CatalogReleaseDetailDto> SeedStaleAsync()
        {
            var saved = await ingestor.UpsertReleaseAsync(document);
            Clock.Now = Clock.Now.AddDays(31);
            return (await Query.GetReleaseAsync(saved.Id))!;
        }

        public void QueueSuccess(StubDiscogsHandler handler)
        {
            handler.EnqueueJson(document.RawJson);
            handler.Enqueue(System.Net.HttpStatusCode.NotFound);
        }

        public void Dispose()
        {
            Db.Dispose();
            http.Dispose();
            cache.Dispose();
            services.Dispose();
        }
    }

    private sealed class WaitingHandler(CancellationTokenSource? caller) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            caller?.Cancel();
            await Task.Delay(Timeout.InfiniteTimeSpan, ct);
            throw new InvalidOperationException();
        }
    }
}
