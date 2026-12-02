using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using MusicHoarder.Api.Persistence;
using Npgsql;

namespace MusicHoarder.Api.Tests.Persistence;

public sealed class OwnerLibraryMigrationTests
{
    [PostgresFact]
    public async Task OwnerLinksStayLocal()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        await using var db = database.NewContext();
        var first = Track(Guid.NewGuid(), "same");
        var second = Track(Guid.NewGuid(), "same");
        db.Songs.AddRange(first, second);
        await db.SaveChangesAsync();

        var other = await db.Set<OwnerAlbum>().SingleAsync(a => a.OwnerUserId == second.OwnerUserId);
        var error = await Assert.ThrowsAsync<PostgresException>(() =>
            db.Set<OwnerSongIdentity>().Where(i => i.SongId == first.Id)
                .ExecuteUpdateAsync(u => u.SetProperty(i => i.AlbumId, other.Id)));
        Assert.Equal(PostgresErrorCodes.ForeignKeyViolation, error.SqlState);

        // Reassignment is supported by existing callers. The old owner loses every song link.
        var previous = first.OwnerUserId;
        first.OwnerUserId = Guid.NewGuid();
        await db.SaveChangesAsync();
        Assert.False(await db.Set<OwnerSongIdentity>().AnyAsync(i => i.OwnerUserId == previous));
        Assert.False(await db.Set<OwnerTrackCredit>().AnyAsync(i => i.OwnerUserId == previous));
        Assert.True(await db.Set<OwnerSongIdentity>().AnyAsync(i => i.OwnerUserId == first.OwnerUserId));
    }

    [PostgresFact]
    public async Task BackfillResumes()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        await using var db = database.NewContext();
        var migrator = db.GetService<IMigrator>();
        await migrator.MigrateAsync("20261125202016_ResumeDiscogsListings");
        var owner = Guid.NewGuid();
        var first = Track(owner, "1");
        var reissue = Track(owner, "2");
        var unmatched = Track(owner, "3");
        first.Artist = " First ; ;\tSecond ; First ";
        reissue.Label = "Reissue";
        unmatched.Album = null;
        db.Songs.AddRange(first, reissue, unmatched);
        await db.SaveChangesAsync();
        await migrator.MigrateAsync();

        Task<int> Batch(int size) => db.Database.SqlQuery<int>(
            $"SELECT mh_backfill_owner_songs({size}) AS \"Value\"").SingleAsync();
        Assert.Equal(1, await Batch(1));
        await using (var transaction = await db.Database.BeginTransactionAsync())
        {
            Assert.Equal(2, await Batch(2));
            await transaction.RollbackAsync();
        }
        Assert.Equal(2, await Batch(2));
        var credits = from credit in db.Set<OwnerTrackCredit>()
                      join artist in db.Set<OwnerArtist>() on credit.ArtistId equals artist.Id
                      where credit.SongId == first.Id orderby credit.Position select artist.Name;
        Assert.Equal(["First", "Second", "First"], await credits.ToListAsync());
        first.Artists = " ; ";
        first.Artist = " Second ; First ";
        await db.SaveChangesAsync();
        Assert.Equal(["Second", "First"], await credits.ToListAsync());
        var ids = await db.Set<OwnerAlbum>().Select(a => a.Id).ToListAsync();
        Assert.Single(ids);
        Assert.Equal(0, await Batch(2));
        Assert.Equal(0, await Batch(2));
        Assert.Equal(ids, await db.Set<OwnerAlbum>().Select(a => a.Id).ToListAsync());
        Assert.Equal(1, await db.Database.SqlQueryRaw<int>("SELECT count(*)::int AS \"Value\" FROM mh_owner_edition_conflicts").SingleAsync());
        var missing = await db.Set<OwnerSongIdentity>().SingleAsync(i => i.SongId == unmatched.Id);
        Assert.Null(missing.AlbumId);
        Assert.Null(missing.ReleaseId);
    }

    private static SongMetadata Track(Guid owner, string file) => new()
    {
        OwnerUserId = owner, FileName = file, SourcePath = "/" + file, Artist = "Artist",
        Album = "Record", IsCompilation = true, Label = "Original", Extension = ".wav",
        FileSizeBytes = 1, LastModifiedUtc = DateTime.UnixEpoch, IndexedAtUtc = DateTime.UnixEpoch
    };
}
