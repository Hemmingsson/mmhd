using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using MusicHoarder.Api.Catalog;
using MusicHoarder.Api.Catalog.Selection;
using MusicHoarder.Api.Persistence;
using MusicHoarder.Api.Tests.Auth;
using MusicHoarder.Api.Tests.Catalog;
using MusicHoarder.Api.Tests.Persistence;

namespace MusicHoarder.Api.Tests.Catalog.Selection;

public sealed class ProfileLockPersistenceTests
{
    [PostgresFact]
    public async Task LockTableMigrates()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        await using var db = database.NewContext();
        var migrations = db.Database.GetMigrations().ToArray();
        var target = Assert.Single(migrations.Where(m => m.EndsWith("CatalogProfileLocks", StringComparison.Ordinal)));
        var targetIndex = Array.IndexOf(migrations, target);
        Assert.True(targetIndex > 0);
        var baseline = migrations[targetIndex - 1];
        var migrator = db.GetService<IMigrator>();

        await migrator.MigrateAsync(baseline);
        Assert.False(await LockTableExistsAsync(db));

        await migrator.MigrateAsync(target);
        await AssertLockContractAsync(db);

        await migrator.MigrateAsync(baseline);
        Assert.False(await LockTableExistsAsync(db));

        await migrator.MigrateAsync(target);
        await AssertLockContractAsync(db);
    }

    [PostgresFact]
    public async Task LockWriteSurvivesRestart()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        var labelId = await SeedLabelAsync(database);

        await using (var db = database.NewContext())
        {
            var writer = new TestCurrentUserAccessor(TestCurrentUserAccessor.OwnerUser);
            var first = await ProfileLocks.SetAsync("label", labelId, "profile", new("Private notes"), writer, db, default);
            Assert.Equal(StatusCodes.Status204NoContent, ((IStatusCodeHttpResult)first).StatusCode);
            var second = await ProfileLocks.SetAsync("label", labelId, "profile", new("Private notes v2"), writer, db, default);
            Assert.Equal(StatusCodes.Status204NoContent, ((IStatusCodeHttpResult)second).StatusCode);
            Assert.Equal(2, await LockRevisionAsync(db, labelId, "profile", TestUsers.OwnerId));
        }

        await using (var db = database.NewContext())
        {
            var profile = new LibraryProfile("Basic Channel", "Shared biography", "SE", null, null, null, [], [], [], [],
                null, CatalogId: labelId);
            var result = await ProfileLocks.ApplyAsync(Results.Ok(profile), "label", TestUsers.OwnerId, db, default);
            var resolved = Assert.IsType<LibraryProfile>(((IValueHttpResult)result).Value);
            Assert.Equal("Private notes v2", resolved.Profile);
            var selection = Assert.Contains("profile", resolved.Selection!);
            Assert.Equal("owner", selection.Source);
            Assert.Equal("manual-lock", selection.Reason);

            var label = await db.CatalogLabels.SingleAsync(l => l.Id == labelId);
            db.CatalogLabels.Remove(label);
            await db.SaveChangesAsync();
            Assert.Equal(0, await LockCountAsync(db, TestUsers.OwnerId));
        }
    }

    [PostgresFact]
    public async Task MissingTableDegrades()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        var labelId = await SeedLabelAsync(database);
        await using var db = database.NewContext();
        await db.Database.ExecuteSqlRawAsync("DROP TABLE catalog_profile_locks");

        var writer = new TestCurrentUserAccessor(TestCurrentUserAccessor.OwnerUser);
        var write = await ProfileLocks.SetAsync("label", labelId, "profile", new("Private notes"), writer, db, default);
        Assert.Equal(StatusCodes.Status503ServiceUnavailable, ((IStatusCodeHttpResult)write).StatusCode);

        var profile = new LibraryProfile("Basic Channel", "Shared biography", "SE", null, null, null, [], [], [], [],
            null, CatalogId: labelId);
        var read = await ProfileLocks.ApplyAsync(Results.Ok(profile), "label", TestUsers.OwnerId, db, default);
        var resolved = Assert.IsType<LibraryProfile>(((IValueHttpResult)read).Value);
        Assert.Equal("Shared biography", resolved.Profile);
        Assert.Null(resolved.Selection);
    }

    private static async Task<int> SeedLabelAsync(PostgresTestDatabase database)
    {
        await using var db = database.NewContext();
        var graph = CatalogTestKit.SeedDiscogsOnlyRelease(db);
        return graph.Label.Id;
    }

    private static Task<bool> LockTableExistsAsync(MusicHoarderDbContext db, CancellationToken ct = default) =>
        db.Database.SqlQueryRaw<bool>("SELECT to_regclass('catalog_profile_locks') IS NOT NULL AS \"Value\"").SingleAsync(ct);

    private static async Task AssertLockContractAsync(MusicHoarderDbContext db)
    {
        Assert.True(await LockTableExistsAsync(db));
        Assert.True(await ConstraintExistsAsync(db, "PK_catalog_profile_locks"));
        Assert.True(await ConstraintExistsAsync(db, "FK_catalog_profile_locks_Users_owner_id"));
        Assert.True(await ConstraintExistsAsync(db, "FK_catalog_profile_locks_CatalogArtists_artist_id"));
        Assert.True(await ConstraintExistsAsync(db, "FK_catalog_profile_locks_CatalogLabels_label_id"));
        Assert.True(await ConstraintExistsAsync(db, "CK_profile_lock_kind"));
        Assert.True(await ConstraintExistsAsync(db, "CK_profile_lock_field"));
        Assert.True(await ConstraintExistsAsync(db, "CK_profile_lock_revision"));
    }

    private static Task<bool> ConstraintExistsAsync(MusicHoarderDbContext db, string name, CancellationToken ct = default) =>
        db.Database.SqlQuery<bool>($"""SELECT EXISTS (SELECT 1 FROM pg_constraint WHERE conname = {name}) AS "Value" """)
            .SingleAsync(ct);

    private static Task<int> LockCountAsync(MusicHoarderDbContext db, Guid ownerId, CancellationToken ct = default) =>
        db.Database.SqlQuery<int>(
            $"""SELECT COUNT(*) AS "Value" FROM catalog_profile_locks WHERE owner_id = {ownerId}""").SingleAsync(ct);

    private static Task<long> LockRevisionAsync(
        MusicHoarderDbContext db, int catalogId, string field, Guid ownerId, CancellationToken ct = default) =>
        db.Database.SqlQuery<long>($"""
            SELECT revision AS "Value"
            FROM catalog_profile_locks
            WHERE owner_id = {ownerId} AND kind = 'label' AND catalog_id = {catalogId} AND field = {field}
            """).SingleAsync(ct);
}
