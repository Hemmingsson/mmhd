using System.Data;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using MusicHoarder.Api.Persistence;

if (args.Length != 1 || !Guid.TryParse(args[0], out var owner) || owner == Guid.Empty ||
    string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("INVENTORY_DATABASE")))
{
    Console.Error.WriteLine("Set INVENTORY_DATABASE and supply one non-empty owner UUID.");
    return 2;
}
var options = new DbContextOptionsBuilder().UseNpgsql(Environment.GetEnvironmentVariable("INVENTORY_DATABASE")).Options;
await using var db = new MusicHoarderDbContext(options);
await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead);
await db.Database.ExecuteSqlRawAsync("SET TRANSACTION READ ONLY");
var songs = await db.Songs.AsNoTracking().Where(s => s.OwnerUserId == owner).OrderBy(s => s.Id)
    .Select(s => new {
        s.Id, s.SourcePath, s.DestinationPath, s.FileName, s.FileSizeBytes, s.DeletedAtUtc, s.Artist, s.AlbumArtist, s.Album, s.Title, s.Artists, s.Year,
        s.TrackNumber, s.DiscNumber, s.TotalTracks, s.TotalDiscs, s.IsCompilation,
        s.ReleaseDate, s.OriginalReleaseDate, s.ReleaseTypePrimary, s.ReleaseTypes,
        s.Genre, s.Tags, s.Label, s.CatalogNumber, s.Upc, s.Isrc, s.MusicBrainzId,
        s.MusicBrainzReleaseId, s.MusicBrainzReleaseGroupId, s.ArtistMusicBrainzIds,
        s.AlbumArtistMusicBrainzId, s.DiscogsReleaseId, s.DiscogsMasterId, s.DiscogsArtistId,
        s.SpotifyId, s.AcoustIdTrackId, s.LrclibId, s.GeniusSongId,
        s.IsManuallyApproved, s.ManuallyApprovedAtUtc, s.OriginalMetadataCaptured,
        s.OriginalLabel, s.OriginalCatalogNumber, s.OriginalAlbumArtist, s.OriginalAlbum,
        s.OriginalTitle, s.OriginalArtist, s.OriginalArtists, s.OriginalYear, s.OriginalSpotifyId,
        s.OriginalMusicBrainzId, s.OriginalIsrc, s.OriginalTrackNumber, s.OriginalDiscNumber,
        s.OriginalTotalTracks, s.OriginalTotalDiscs, s.OriginalIsCompilation,
        s.OriginalReleaseTypePrimary, s.OriginalReleaseTypes
    }).ToListAsync();
var aliases = await db.ArtistAliases.AsNoTracking().Where(a => a.OwnerUserId == owner).OrderBy(a => a.Id)
    .Select(a => new { a.AliasKey, a.CanonicalName }).ToListAsync();
await transaction.CommitAsync();

static string Key(string? text) => text?.Trim().ToUpperInvariant() ?? "";
var albums = songs.GroupBy(s => (artist: Key(s.AlbumArtist ?? s.Artist), album: Key(s.Album)))
    .Select(group => {
        var conflicts = new SortedDictionary<string, string[]>(StringComparer.Ordinal);
        void Check(string field, IEnumerable<string?> evidence)
        {
            var values = evidence.OfType<string>().Where(v => !string.IsNullOrWhiteSpace(v))
                .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
            if (values.Length > 1) conflicts.Add(field, values);
        }
        Check("Album", group.Select(s => s.Album));
        Check("AlbumArtist", group.Select(s => s.AlbumArtist));
        Check("Label", group.Select(s => s.Label));
        Check("CatalogNumber", group.Select(s => s.CatalogNumber));
        Check("Year", group.Select(s => s.Year?.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        Check("ReleaseDate", group.Select(s => s.ReleaseDate));
        Check("Upc", group.Select(s => s.Upc));
        Check("DiscogsReleaseId", group.Select(s => s.DiscogsReleaseId?.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        Check("MusicBrainzReleaseId", group.Select(s => s.MusicBrainzReleaseId));
        Check("MusicBrainzReleaseGroupId", group.Select(s => s.MusicBrainzReleaseGroupId));
        Check("AlbumArtistMusicBrainzId", group.Select(s => s.AlbumArtistMusicBrainzId));
        Check("OriginalReleaseDate", group.Select(s => s.OriginalReleaseDate));
        Check("ReleaseTypePrimary", group.Select(s => s.ReleaseTypePrimary));
        Check("ReleaseTypes", group.Select(s => s.ReleaseTypes));
        Check("DiscogsMasterId", group.Select(s => s.DiscogsMasterId?.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        Check("TotalDiscs", group.Select(s => s.TotalDiscs?.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        Check("TotalTracks", group.Select(s => s.TotalTracks?.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        Check("IsCompilation", group.Select(s => s.IsCompilation.ToString()));
        var ambiguousEdition = conflicts.Keys.Any(k => k is not ("Album" or "AlbumArtist"));
        return new { group.Key.artist, group.Key.album, tracks = group.Count(), ambiguousEdition, conflicts };
    }).ToArray();
var fingerprint = Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new { owner, songs, aliases })));
Console.WriteLine(JsonSerializer.Serialize(new {
    version = 1, owner, fingerprint, songCount = songs.Count, albumCount = albums.Length,
    compilationTrackCount = songs.Count(s => s.IsCompilation), aliasCount = aliases.Count,
    ambiguousEditionCount = albums.Count(a => a.ambiguousEdition), albums, aliases, songs
}, new JsonSerializerOptions { WriteIndented = true }));
return 0;
