using Microsoft.EntityFrameworkCore;
using MusicHoarder.Api.Persistence;

var owner = Guid.Parse("11111111-1111-1111-1111-111111111111");
var other = Guid.Parse("22222222-2222-2222-2222-222222222222");
var connection = new Npgsql.NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable("INVENTORY_DATABASE"));
if (connection.Host != "127.0.0.1" || connection.Database != "vnpxop6s")
    throw new InvalidOperationException("Fixture requires a disposable local database named vnpxop6s.");
using var db = new MusicHoarderDbContext(new DbContextOptionsBuilder().UseNpgsql(connection.ConnectionString).Options);
if (args is ["--snapshot"])
{
    // Include all columns and both owners, including fields outside the inventory projection.
    await db.Database.OpenConnectionAsync();
    foreach (var table in new[] { "Songs", "ArtistAliases" })
    {
        using var command = db.Database.GetDbConnection().CreateCommand();
        command.CommandText = $"SELECT to_jsonb(t)::text FROM \"{table}\" t ORDER BY t.\"Id\"";
        using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync()) Console.WriteLine(reader.GetString(0));
    }
    return;
}
if (args is ["--move-path"] or ["--restore-path"])
{
    var song = await db.Songs.SingleAsync(s => s.OwnerUserId == owner && s.FileName == "First");
    song.SourcePath = args[0] == "--move-path" ? "/Moved/First" : "/First";
    await db.SaveChangesAsync();
    return;
}
if (!await db.Database.EnsureCreatedAsync())
    throw new InvalidOperationException("Fixture requires an empty database.");
foreach (var (account, label) in new[] { (owner, "First"), (owner, "Second"), (other, "Other-only") })
{
    db.Songs.Add(new SongMetadata {
        OwnerUserId = account, Album = "Example", AlbumArtist = "Band", Label = label,
        CatalogNumber = label, IsCompilation = true, Genre = "Jazz", Tags = ["Fusion"],
        OriginalLabel = "Original", OriginalMetadataCaptured = true, IsManuallyApproved = true,
        FileName = label, SourcePath = "/" + label, Extension = ".wav", FileSizeBytes = 1,
        LastModifiedUtc = DateTime.UnixEpoch, IndexedAtUtc = DateTime.UnixEpoch
    });
}
foreach (var releaseGroup in new[] { "group-a", "group-b" })
{
    db.Songs.Add(new SongMetadata {
        OwnerUserId = owner, Album = "Separate editions", AlbumArtist = "Band",
        MusicBrainzReleaseGroupId = releaseGroup, FileName = releaseGroup,
        SourcePath = "/" + releaseGroup, Extension = ".wav", FileSizeBytes = 1,
        LastModifiedUtc = DateTime.UnixEpoch, IndexedAtUtc = DateTime.UnixEpoch
    });
}
db.ArtistAliases.Add(new ArtistAlias { OwnerUserId = owner, AliasKey = "variant", CanonicalName = "Band" });
await db.SaveChangesAsync();
