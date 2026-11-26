using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using MusicHoarder.Api.Catalog.Ingestion;
using MusicHoarder.Api.Discogs;
using MusicHoarder.Api.Persistence;
using MusicHoarder.Api.Tests.Persistence;

namespace MusicHoarder.Api.Tests.Catalog.Ingestion;

/// <summary>Release upserts must commit atomically (Acceptance A4).</summary>
public class CatalogIngestorTransactionTests
{
    [PostgresFact]
    public async Task Retrying_postgres_configuration_allows_atomic_release_upsert()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        await using var db = database.NewRetryingContext();
        var ingestor = new CatalogIngestor(
            db,
            CatalogIngestionTestKit.Clock(),
            CatalogIngestionTestKit.Monitor(CatalogIngestionTestKit.Options()));
        var doc = CatalogIngestionTestKit.Document<DiscogsRelease>("release-1545313-cd-album.json");

        var release = await ingestor.UpsertReleaseAsync(doc);

        Assert.Equal(doc.Value.Id, release.DiscogsId);
        await using var verify = database.NewRetryingContext();
        Assert.Equal(1, await verify.CatalogReleases.CountAsync(r => r.DiscogsId == doc.Value.Id));
        Assert.True(await verify.CatalogTracks.AnyAsync(t => t.ReleaseId == release.Id));
        Assert.True(await verify.CatalogRawSnapshots.AnyAsync(s => s.ResourceKind == "release" && s.DiscogsId == doc.Value.Id));
    }

    /// <summary>
    /// In-memory has no transactions; atomic rollback is proven on Postgres only. The fixture release
    /// writes artist/label stubs and release images before the snapshot save; all must roll back with
    /// the release graph, not only releases, tracks, and raw snapshots (Acceptance A4).
    /// </summary>
    [PostgresFact]
    public async Task Failed_release_upsert_does_not_persist_partial_rows()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        var failOnSnapshot = new FailingSaveInterceptor(ctx =>
            ctx.ChangeTracker.Entries<CatalogRawSnapshot>().Any(e => e.State == EntityState.Added));
        await using var db = database.NewContext(interceptors: failOnSnapshot);
        var ingestor = new CatalogIngestor(
            db,
            CatalogIngestionTestKit.Clock(),
            CatalogIngestionTestKit.Monitor(CatalogIngestionTestKit.Options()));

        var doc = CatalogIngestionTestKit.Document<DiscogsRelease>("release-1545313-cd-album.json");
        await Assert.ThrowsAsync<SimulatedSaveFailure>(() => ingestor.UpsertReleaseAsync(doc));

        await using var verify = database.NewContext();
        Assert.False(await verify.CatalogReleases.AnyAsync(r => r.DiscogsId == doc.Value.Id));
        Assert.False(await verify.CatalogTracks.AnyAsync());
        Assert.False(await verify.CatalogRawSnapshots.AnyAsync());
        Assert.False(await verify.CatalogArtists.AnyAsync());
        Assert.False(await verify.CatalogLabels.AnyAsync());
        Assert.False(await verify.CatalogImages.AnyAsync());
    }

    private sealed class SimulatedSaveFailure() : Exception("simulated save failure");

    private sealed class FailingSaveInterceptor(Func<DbContext, bool> shouldFail) : SaveChangesInterceptor
    {
        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (eventData.Context is { } ctx && shouldFail(ctx))
                throw new SimulatedSaveFailure();
            return base.SavingChangesAsync(eventData, result, cancellationToken);
        }
    }
}
