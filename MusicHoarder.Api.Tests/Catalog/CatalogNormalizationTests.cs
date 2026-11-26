using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;
using MusicHoarder.Api.Auth;
using MusicHoarder.Api.Catalog;
using MusicHoarder.Api.Catalog.Selection;
using MusicHoarder.Api.Persistence;
using MusicHoarder.Api.Tests.Auth;
using MusicHoarder.Api.Tests.Persistence;

namespace MusicHoarder.Api.Tests.Catalog;

public class CatalogNormalizationTests
{
    [Fact]
    public async Task EditionPersonalTag_unfiltered_context_sees_all_users_tags_matching_neighbors()
    {
        var options = CatalogTestKit.SharedOptions();
        int releaseId;
        await using (var seed = new MusicHoarderDbContext(options))
        {
            var graph = CatalogTestKit.SeedDiscogsOnlyRelease(seed);
            releaseId = graph.Release.Id;
            seed.EditionPersonalTags.AddRange(
                new EditionPersonalTag { UserId = CatalogTestKit.OwnerA, ReleaseId = releaseId, Term = "dub-classic" },
                new EditionPersonalTag { UserId = CatalogTestKit.OwnerB, ReleaseId = releaseId, Term = "late-night" });
            await seed.SaveChangesAsync();
        }

        // Background/system context (no ICurrentUserAccessor) must see every user's tags,
        // matching neighboring user-scoped entities (Songs, CatalogProfileLocks, etc.).
        await using var background = new MusicHoarderDbContext(options);
        var allTerms = await background.EditionPersonalTags
            .Where(t => t.ReleaseId == releaseId)
            .OrderBy(t => t.Term)
            .Select(t => t.Term)
            .ToListAsync();
        Assert.Equal(["dub-classic", "late-night"], allTerms);
    }

    [Fact]
    public async Task EditionPersonalTag_filtered_context_scopes_to_current_user_and_hides_when_signed_out()
    {
        var options = CatalogTestKit.SharedOptions();
        int releaseId;
        await using (var seed = new MusicHoarderDbContext(options))
        {
            var graph = CatalogTestKit.SeedDiscogsOnlyRelease(seed);
            releaseId = graph.Release.Id;
            seed.EditionPersonalTags.AddRange(
                new EditionPersonalTag { UserId = CatalogTestKit.OwnerA, ReleaseId = releaseId, Term = "owner-tag" },
                new EditionPersonalTag { UserId = CatalogTestKit.OwnerB, ReleaseId = releaseId, Term = "friend-tag" });
            await seed.SaveChangesAsync();
        }

        await using var ownerCtx = CatalogTestKit.ContextOn(options, CatalogTestKit.OwnerA);
        Assert.Equal(["owner-tag"], await ownerCtx.EditionPersonalTags.Select(t => t.Term).ToListAsync());

        await using var friendCtx = CatalogTestKit.ContextOn(options, CatalogTestKit.OwnerB);
        Assert.Equal(["friend-tag"], await friendCtx.EditionPersonalTags.Select(t => t.Term).ToListAsync());

        await using var signedOutCtx = new MusicHoarderDbContext(options, new TestCurrentUserAccessor());
        Assert.Empty(await signedOutCtx.EditionPersonalTags.ToListAsync());
    }

    [Fact]
    public async Task CatalogProfileLock_query_filter_matches_neighbors()
    {
        var options = CatalogTestKit.SharedOptions();
        int artistId;
        await using (var seed = new MusicHoarderDbContext(options))
        {
            var graph = CatalogTestKit.SeedDiscogsOnlyRelease(seed);
            artistId = graph.Artist.Id;
            seed.CatalogProfileLocks.AddRange(
                new CatalogProfileLock
                {
                    OwnerUserId = CatalogTestKit.OwnerA,
                    EntityKind = CatalogEntityKind.Artist,
                    EntityId = artistId,
                    Field = CatalogProfileLockField.Profile,
                    Value = "Owner bio",
                    Revision = 1,
                },
                new CatalogProfileLock
                {
                    OwnerUserId = CatalogTestKit.OwnerB,
                    EntityKind = CatalogEntityKind.Artist,
                    EntityId = artistId,
                    Field = CatalogProfileLockField.Profile,
                    Value = "Friend bio",
                    Revision = 1,
                });
            await seed.SaveChangesAsync();
        }

        await using var background = new MusicHoarderDbContext(options);
        Assert.Equal(2, await background.CatalogProfileLocks.CountAsync());

        await using var ownerCtx = CatalogTestKit.ContextOn(options, CatalogTestKit.OwnerA);
        var ownerLock = Assert.Single(await ownerCtx.CatalogProfileLocks.ToListAsync());
        Assert.Equal("Owner bio", ownerLock.Value);

        await using var signedOutCtx = new MusicHoarderDbContext(options, new TestCurrentUserAccessor());
        Assert.Empty(await signedOutCtx.CatalogProfileLocks.ToListAsync());
    }

    [Fact]
    public async Task ProfileLocks_set_apply_and_remove_work_with_normalized_enums()
    {
        await using var db = CatalogTestKit.NewContext(CatalogTestKit.OwnerA);
        var graph = CatalogTestKit.SeedDiscogsOnlyRelease(db);
        var owner = new TestCurrentUserAccessor(TestCurrentUserAccessor.OwnerUser);

        Assert.Equal(StatusCodes.Status400BadRequest,
            ((IStatusCodeHttpResult)await ProfileLocks.SetAsync("release", graph.Release.Id, "profile", new("nope"), owner, db, default)).StatusCode);
        Assert.Equal(StatusCodes.Status400BadRequest,
            ((IStatusCodeHttpResult)await ProfileLocks.SetAsync("artist", graph.Artist.Id, "unknown", new("nope"), owner, db, default)).StatusCode);
        Assert.Equal(StatusCodes.Status400BadRequest,
            ((IStatusCodeHttpResult)await ProfileLocks.SetAsync("artist", graph.Artist.Id, "image", new("javascript:alert(1)"), owner, db, default)).StatusCode);
        Assert.Equal(StatusCodes.Status404NotFound,
            ((IStatusCodeHttpResult)await ProfileLocks.SetAsync("artist", 999999, "profile", new("bio"), owner, db, default)).StatusCode);

        Assert.Equal(StatusCodes.Status204NoContent,
            ((IStatusCodeHttpResult)await ProfileLocks.SetAsync("artist", graph.Artist.Id, "profile", new("Custom bio"), owner, db, default)).StatusCode);
        var stored = await db.CatalogProfileLocks.SingleAsync();
        Assert.Equal(CatalogEntityKind.Artist, stored.EntityKind);
        Assert.Equal(CatalogProfileLockField.Profile, stored.Field);
        Assert.Equal(1, stored.Revision);

        // Same value keeps revision; changed value increments revision.
        await ProfileLocks.SetAsync("artist", graph.Artist.Id, "profile", new("Custom bio"), owner, db, default);
        Assert.Equal(1, (await db.CatalogProfileLocks.AsNoTracking().SingleAsync()).Revision);

        await ProfileLocks.SetAsync("artist", graph.Artist.Id, "profile", new("Updated bio"), owner, db, default);
        Assert.Equal(2, (await db.CatalogProfileLocks.AsNoTracking().SingleAsync()).Revision);

        var baseProfile = new LibraryProfile(
            graph.Artist.Name, "Discogs bio", "DE", null, null, null, [], [], [], [], null,
            DiscogsId: graph.Artist.DiscogsId, CatalogId: graph.Artist.Id);
        var applied = await ProfileLocks.ApplyAsync(Results.Ok(baseProfile), "artist", CatalogTestKit.OwnerA, db, default);
        var updated = Assert.IsType<LibraryProfile>(((IValueHttpResult)applied).Value);
        Assert.Equal("Updated bio", updated.Profile);
        Assert.Equal("owner", updated.Selection!["profile"].Source);
        Assert.Equal("manual-lock", updated.Selection["profile"].Reason);
        Assert.StartsWith("2-", updated.Selection["profile"].EvidenceVersion);

        // Other users do not inherit OwnerA's private lock.
        var otherApplied = await ProfileLocks.ApplyAsync(Results.Ok(baseProfile), "artist", CatalogTestKit.OwnerB, db, default);
        Assert.Equal("Discogs bio", Assert.IsType<LibraryProfile>(((IValueHttpResult)otherApplied).Value).Profile);

        Assert.Equal(StatusCodes.Status204NoContent,
            ((IStatusCodeHttpResult)await ProfileLocks.RemoveAsync("artist", graph.Artist.Id, "profile", owner, db, default)).StatusCode);
        Assert.Empty(await db.CatalogProfileLocks.ToListAsync());
    }

    [Fact]
    public void Polymorphic_catalog_tables_share_uniform_PascalCase_and_generated_column_FK_model()
    {
        var options = new DbContextOptionsBuilder<MusicHoarderDbContext>()
            .UseNpgsql("Host=localhost;Database=unused")
            .Options;
        using var db = new MusicHoarderDbContext(options);
        var model = db.GetService<IDesignTimeModel>().Model;

        var specs = new (Type ClrType, string TableName, string[] ExpectedFkColumns)[]
        {
            (typeof(CatalogUrl), "CatalogUrls", ["ArtistId", "LabelId", "MasterId", "ReleaseId"]),
            (typeof(CatalogImage), "CatalogImages", ["ArtistId", "LabelId", "MasterId", "ReleaseId"]),
            (typeof(CatalogExternalId), "CatalogExternalIds", ["ArtistId", "LabelId", "MasterId", "ReleaseId"]),
            (typeof(CatalogProfileLock), "CatalogProfileLocks", ["ArtistId", "LabelId"]),
        };

        foreach (var (clrType, tableName, expectedFkColumns) in specs)
        {
            var entity = model.FindEntityType(clrType)!;
            Assert.Equal(tableName, entity.GetTableName());
            Assert.Contains(entity.GetCheckConstraints(), c => c.Name == $"CK_{tableName}_EntityKind");

            foreach (var fkCol in expectedFkColumns)
            {
                var prop = entity.FindProperty(fkCol);
                Assert.NotNull(prop);
                Assert.True(prop!.GetIsStored());
                Assert.Contains("\"EntityKind\"", prop.GetComputedColumnSql());
                Assert.Contains(entity.GetForeignKeys(),
                    fk => fk.Properties.Any(p => p.Name == fkCol) && fk.DeleteBehavior == DeleteBehavior.Cascade);
            }
        }
    }

    [PostgresFact]
    public async Task Postgres_polymorphic_FKs_reject_orphans_and_cascade_on_target_delete()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        await using var db = database.NewContext();
        var graph = CatalogTestKit.SeedDiscogsOnlyRelease(db);

        // Add one row of each polymorphic type pointing at the artist + release.
        db.CatalogExternalIds.Add(new CatalogExternalId
        {
            EntityKind = CatalogEntityKind.Artist,
            EntityId = graph.Artist.Id,
            Provider = "Deezer",
            ExternalId = "dz-1001",
            Source = "test",
            CreatedAtUtc = DateTime.UtcNow,
        });
        db.CatalogImages.Add(new CatalogImage
        {
            EntityKind = CatalogEntityKind.Artist,
            EntityId = graph.Artist.Id,
            Sequence = 0,
            Type = "primary",
            SourceUrl = "https://img.discogs.com/artist.jpg",
            Status = CatalogImageStatus.Remote,
            SeenAtUtc = DateTime.UtcNow,
        });
        db.CatalogProfileLocks.Add(new CatalogProfileLock
        {
            OwnerUserId = WellKnownUsers.OwnerId,
            EntityKind = CatalogEntityKind.Artist,
            EntityId = graph.Artist.Id,
            Field = CatalogProfileLockField.Profile,
            Value = "Locked artist bio",
            Revision = 1,
        });
        await db.SaveChangesAsync();

        // Deleting the artist must cascade-delete its URLs, images, external IDs, and profile locks.
        db.CatalogArtists.Remove(graph.Artist);
        await db.SaveChangesAsync();

        Assert.False(await db.CatalogUrls.AnyAsync(u => u.EntityKind == CatalogEntityKind.Artist && u.EntityId == graph.Artist.Id));
        Assert.False(await db.CatalogImages.AnyAsync(i => i.EntityKind == CatalogEntityKind.Artist && i.EntityId == graph.Artist.Id));
        Assert.False(await db.CatalogExternalIds.AnyAsync(e => e.EntityKind == CatalogEntityKind.Artist && e.EntityId == graph.Artist.Id));
        Assert.False(await db.CatalogProfileLocks.AnyAsync(l => l.EntityKind == CatalogEntityKind.Artist && l.EntityId == graph.Artist.Id));

        // Deleting the release must cascade-delete its URLs and images too.
        db.CatalogReleases.Remove(graph.Release);
        await db.SaveChangesAsync();
        Assert.False(await db.CatalogUrls.AnyAsync(u => u.EntityKind == CatalogEntityKind.Release && u.EntityId == graph.Release.Id));
        Assert.False(await db.CatalogImages.AnyAsync(i => i.EntityKind == CatalogEntityKind.Release && i.EntityId == graph.Release.Id));

        // Dangling polymorphic inserts must be rejected by the generated-column FK.
        await using var orphanDb = database.NewContext();
        orphanDb.CatalogUrls.Add(new CatalogUrl
        {
            EntityKind = CatalogEntityKind.Artist,
            EntityId = 999_999,
            Sequence = 0,
            Url = "https://orphan.example.com",
        });
        await Assert.ThrowsAsync<DbUpdateException>(() => orphanDb.SaveChangesAsync());
    }

    [PostgresFact]
    public async Task Postgres_ProfileLocks_upsert_and_apply_work_end_to_end()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        await using var db = database.NewContext();
        var graph = CatalogTestKit.SeedDiscogsOnlyRelease(db);
        var owner = new TestCurrentUserAccessor(TestCurrentUserAccessor.OwnerUser);

        Assert.Equal(StatusCodes.Status204NoContent,
            ((IStatusCodeHttpResult)await ProfileLocks.SetAsync("label", graph.Label.Id, "country", new("DE"), owner, db, default)).StatusCode);
        Assert.Equal(StatusCodes.Status204NoContent,
            ((IStatusCodeHttpResult)await ProfileLocks.SetAsync("label", graph.Label.Id, "country", new("DE"), owner, db, default)).StatusCode);
        Assert.Equal(1, (await db.CatalogProfileLocks.AsNoTracking().SingleAsync()).Revision);

        Assert.Equal(StatusCodes.Status204NoContent,
            ((IStatusCodeHttpResult)await ProfileLocks.SetAsync("label", graph.Label.Id, "country", new("SE"), owner, db, default)).StatusCode);
        Assert.Equal(2, (await db.CatalogProfileLocks.AsNoTracking().SingleAsync()).Revision);

        var baseProfile = new LibraryProfile(
            graph.Label.Name, null, "US", null, null, null, [], [], [], [], null,
            DiscogsId: graph.Label.DiscogsId, CatalogId: graph.Label.Id);
        var applied = await ProfileLocks.ApplyAsync(Results.Ok(baseProfile), "label", WellKnownUsers.OwnerId, db, default);
        Assert.Equal("SE", Assert.IsType<LibraryProfile>(((IValueHttpResult)applied).Value).Country);

        Assert.Equal(StatusCodes.Status204NoContent,
            ((IStatusCodeHttpResult)await ProfileLocks.RemoveAsync("label", graph.Label.Id, "country", owner, db, default)).StatusCode);
        Assert.Empty(await db.CatalogProfileLocks.AsNoTracking().ToListAsync());
    }

    [PostgresFact]
    public async Task Postgres_migration_preserves_legacy_profile_locks_and_purges_orphans()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        await using var db = database.NewContext();
        var migrator = db.GetService<IMigrator>();

        // Roll back one migration to the pre-normalization schema (with catalog_profile_locks and unguarded URLs).
        await migrator.MigrateAsync("20261126124509_CollapseCatalogReleaseClassifications");

        var artist = new CatalogArtist { DiscogsId = 4242, Name = "Legacy Artist" };
        var label = new CatalogLabel { DiscogsId = 7373, Name = "Legacy Label" };
        db.CatalogArtists.Add(artist);
        db.CatalogLabels.Add(label);
        await db.SaveChangesAsync();

        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO catalog_profile_locks (owner_id, kind, catalog_id, field, value, revision)
            VALUES ({WellKnownUsers.OwnerId}, 'artist', {artist.Id}, 'profile', 'Migrated bio', 3),
                   ({WellKnownUsers.OwnerId}, 'label', {label.Id}, 'country', 'SE', 2);
            """);
        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO "CatalogUrls" ("EntityKind", "EntityId", "Sequence", "Url")
            VALUES (0, {artist.Id}, 0, 'https://valid.example.com'),
                   (0, 999999, 0, 'https://orphan.example.com');
            """);

        // Re-apply normalization migration: legacy locks are migrated and orphan URL is purged.
        await migrator.MigrateAsync();

        var migrated = await db.CatalogProfileLocks.AsNoTracking()
            .OrderBy(l => l.EntityKind)
            .ToListAsync();
        Assert.Equal(2, migrated.Count);

        Assert.Equal(WellKnownUsers.OwnerId, migrated[0].OwnerUserId);
        Assert.Equal(CatalogEntityKind.Artist, migrated[0].EntityKind);
        Assert.Equal(artist.Id, migrated[0].EntityId);
        Assert.Equal(CatalogProfileLockField.Profile, migrated[0].Field);
        Assert.Equal("Migrated bio", migrated[0].Value);
        Assert.Equal(3, migrated[0].Revision);

        Assert.Equal(WellKnownUsers.OwnerId, migrated[1].OwnerUserId);
        Assert.Equal(CatalogEntityKind.Label, migrated[1].EntityKind);
        Assert.Equal(label.Id, migrated[1].EntityId);
        Assert.Equal(CatalogProfileLockField.Country, migrated[1].Field);
        Assert.Equal("SE", migrated[1].Value);
        Assert.Equal(2, migrated[1].Revision);

        Assert.False(await db.CatalogUrls.AsNoTracking().AnyAsync(u => u.EntityId == 999999));
        Assert.True(await db.CatalogUrls.AsNoTracking().AnyAsync(u => u.EntityKind == CatalogEntityKind.Artist && u.EntityId == artist.Id));
    }
}
