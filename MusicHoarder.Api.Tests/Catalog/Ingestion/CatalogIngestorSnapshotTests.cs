using Microsoft.EntityFrameworkCore;
using MusicHoarder.Api.Catalog.Ingestion;
using MusicHoarder.Api.Discogs;
using MusicHoarder.Api.Persistence;
using MusicHoarder.Api.Tests.Persistence;

namespace MusicHoarder.Api.Tests.Catalog.Ingestion;

public class CatalogIngestorSnapshotTests
{
    private static CatalogIngestor Create(MusicHoarderDbContext db, CatalogIngestionTestKit.FixedTimeProvider? clock = null)
    {
        clock ??= CatalogIngestionTestKit.Clock();
        return new CatalogIngestor(db, clock, CatalogIngestionTestKit.Monitor(CatalogIngestionTestKit.Options()));
    }

    /// <summary>In-memory does not enforce the unique index; see the Postgres twin.</summary>
    [Fact]
    public async Task Snapshot_A_then_B_then_A_succeeds_and_makes_A_latest_again_in_memory()
    {
        await using var db = CatalogIngestionTestKit.NewContext();
        var clock = CatalogIngestionTestKit.Clock();
        var ingestor = Create(db, clock);

        var baseDoc = CatalogIngestionTestKit.Document<DiscogsRelease>("release-1545313-cd-album.json");
        var payloadA = baseDoc.RawJson;
        var payloadB = payloadA + "\n";
        var discogsId = baseDoc.Value.Id;

        await ingestor.UpsertReleaseAsync(new DiscogsDocument<DiscogsRelease>(baseDoc.Value, payloadA));
        clock.Now = clock.Now.AddMinutes(1);
        await ingestor.UpsertReleaseAsync(new DiscogsDocument<DiscogsRelease>(baseDoc.Value, payloadB));
        clock.Now = clock.Now.AddMinutes(1);
        await ingestor.UpsertReleaseAsync(new DiscogsDocument<DiscogsRelease>(baseDoc.Value, payloadA));

        var snapshots = await db.CatalogRawSnapshots.AsNoTracking()
            .Where(s => s.ResourceKind == "release" && s.DiscogsId == discogsId)
            .OrderByDescending(s => s.FetchedAtUtc).ThenByDescending(s => s.Id)
            .ToListAsync();

        Assert.Equal(2, snapshots.Count);
        Assert.Equal(payloadA, snapshots[0].PayloadJson);
        Assert.Equal(payloadB, snapshots[1].PayloadJson);
        Assert.Equal(clock.Now.UtcDateTime, snapshots[0].FetchedAtUtc);
    }

    [PostgresFact]
    public async Task Snapshot_A_then_B_then_A_succeeds_and_makes_A_latest_again()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        await using var db = database.NewContext();
        var clock = CatalogIngestionTestKit.Clock();
        var ingestor = Create(db, clock);

        var baseDoc = CatalogIngestionTestKit.Document<DiscogsRelease>("release-1545313-cd-album.json");
        var payloadA = baseDoc.RawJson;
        var payloadB = payloadA + "\n";
        var discogsId = baseDoc.Value.Id;

        await ingestor.UpsertReleaseAsync(new DiscogsDocument<DiscogsRelease>(baseDoc.Value, payloadA));
        clock.Now = clock.Now.AddMinutes(1);
        await ingestor.UpsertReleaseAsync(new DiscogsDocument<DiscogsRelease>(baseDoc.Value, payloadB));
        clock.Now = clock.Now.AddMinutes(1);
        await ingestor.UpsertReleaseAsync(new DiscogsDocument<DiscogsRelease>(baseDoc.Value, payloadA));

        var snapshots = await db.CatalogRawSnapshots.AsNoTracking()
            .Where(s => s.ResourceKind == "release" && s.DiscogsId == discogsId)
            .OrderByDescending(s => s.FetchedAtUtc).ThenByDescending(s => s.Id)
            .ToListAsync();

        Assert.Equal(2, snapshots.Count);
        Assert.Equal(payloadA, snapshots[0].PayloadJson);
        Assert.Equal(payloadB, snapshots[1].PayloadJson);
    }
}