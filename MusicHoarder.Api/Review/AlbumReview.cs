using System.Security.Cryptography;
using System.Text.Json;
using MusicHoarder.Api.Matching;
using MusicHoarder.Api.Persistence;

namespace MusicHoarder.Api.Review;

public sealed record ReviewReleaseTrack(string Title, string? Artist, int? Disc, int? Number, int? DurationSeconds, string? Position);
public sealed record ReviewRelease(string Source, long Id, string Album, string Artist, int? Year,
    string? Label, string? CatalogNumber, long? MasterId, ReviewReleaseTrack[] Tracks);
public sealed record ReviewFile(int Id, string FileName, string? Title, string? Artist, string? Label, string? CatalogNumber, int? TrackIndex);
public sealed record AlbumPreview(ReviewRelease Release, ReviewFile[] Files, string Version);

internal static class AlbumReview
{
    // Preserve version qualifiers ("live", "remix") in both title and artist keys.
    private static string Key(string? value) => TitleNormalizer.NormalizeArtistKey(value);

    internal static AlbumPreview Preview(ReviewRelease release, IReadOnlyList<SongMetadata> songs)
    {
        var remote = release.Tracks.Select((t, i) => (Track: t, Index: i))
            .ToLookup(t => (Key(t.Track.Title), Key(t.Track.Artist)));
        var evidence = songs.OrderBy(s => s.Id).Select(s =>
        {
            var title = s.OriginalMetadataCaptured ? s.OriginalTitle : s.Title;
            var artist = s.OriginalMetadataCaptured ? s.OriginalArtist : s.Artist;
            var key = (Title: Key(title), Artist: Key(artist));
            var choices = remote[key]
                .Where(t => key.Title.Length > 0 && key.Artist.Length > 0
                    && !(t.Track.DurationSeconds is > 0 && s.DurationSeconds is > 0
                        && Math.Abs(t.Track.DurationSeconds.Value - s.DurationSeconds.Value) > 6))
                .ToArray();
            return (File: new ReviewFile(s.Id, s.FileName, title, artist, s.Label, s.CatalogNumber, choices.Length == 1 ? choices[0].Index : null), Choices: choices);
        }).ToArray();
        var claims = evidence.SelectMany(e => e.Choices).ToLookup(t => t.Index);
        var files = evidence.Select(e => e.File.TrackIndex is int i && claims[i].Count() > 1
            ? e.File with { TrackIndex = null } : e.File).ToArray();
        var reviewedState = songs.OrderBy(s => s.Id).Select(s => new
        {
            s.Album, s.AlbumArtist, s.LastModifiedUtc, s.EnrichmentError, s.MatchedBy, s.MatchConfidence,
        });
        var snapshot = JsonSerializer.SerializeToUtf8Bytes(new { release, files, reviewedState });
        var version = Convert.ToHexString(SHA256.HashData(snapshot));
        return new AlbumPreview(release, files, version);
    }

    internal static void Apply(SongMetadata song, ReviewRelease release, ReviewReleaseTrack track, string? label, string? catalogNumber)
    {
        song.CaptureOriginalMetadata();
        var sameEdition = release.Source == "discogs" && song.DiscogsReleaseId == release.Id;
        if (!sameEdition)
        {
            // An earlier match may have identified a different pressing. An old release id
            // or full release date would override the reviewed album when the file is tagged.
            song.MusicBrainzReleaseId = null;
            song.MusicBrainzReleaseGroupId = null;
            song.ReleaseDate = null;
            song.Upc = null;
        }
        if (Key(song.AlbumArtist) != Key(release.Artist))
        {
            song.AlbumArtistMusicBrainzId = null;
            song.AlbumArtistSort = null;
            song.DiscogsArtistId = null;
        }
        if (Key(song.Artist) != Key(track.Artist))
        {
            song.Artists = song.OriginalArtists;
            song.ArtistMusicBrainzIds = null;
            song.ArtistSort = null;
        }
        song.Title = track.Title;
        song.Artist = track.Artist;
        song.AlbumArtist = release.Artist;
        song.Album = release.Album;
        song.Year = release.Year;
        song.DiscNumber = track.Disc;
        song.TrackNumber = track.Number;
        song.TotalDiscs = release.Tracks.Max(t => t.Disc);
        song.TotalTracks = release.Tracks.Count(t => t.Disc == track.Disc);
        song.IsCompilation = release.Artist.Equals("Various Artists", StringComparison.OrdinalIgnoreCase);
        song.DiscogsReleaseId = release.Source == "discogs" ? release.Id : null;
        song.DiscogsMasterId = release.MasterId;
        if (label != null) song.Label = string.IsNullOrWhiteSpace(label) ? null : label.Trim();
        if (catalogNumber != null) song.CatalogNumber = string.IsNullOrWhiteSpace(catalogNumber) ? null : catalogNumber.Trim();
        song.EnrichmentStatus = EnrichmentStatus.Matched;
        song.EnrichmentError = null;
        song.MatchConfidence = null;
        song.MatchWarnings = null;
        song.MatchedBy = release.Source == "discogs" ? "Discogs album review" : "Apple Music album review";
        song.LockManualApproval();
        song.ResetLibraryBuild();
    }
}
