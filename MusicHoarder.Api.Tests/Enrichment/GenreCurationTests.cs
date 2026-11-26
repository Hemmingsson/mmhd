using MusicHoarder.Api.Enrichment;
using MusicHoarder.Api.Persistence;

namespace MusicHoarder.Api.Tests.Enrichment;

public class GenreCurationTests
{
    private const double AutoUpgrade = 0.96;

    [Fact]
    public void CuratedGenre_WrongMatchAtLowConsensus_IsProposedNotApplied()
    {
        var song = Song(genre: "Rock");
        var changes = Merge(song, Winner(genre: "Jazz; Bebop"), confidence: 0.92, providers: 1);

        Assert.Equal("Rock", song.Genre);
        Assert.Contains(changes, c => c is { Field: "Genre", Applied: false, NewValue: "Jazz; Bebop" });
    }

    [Fact]
    public void CuratedGenre_WrongMatchAtHighConsensus_IsUpgraded()
    {
        var song = Song(genre: "Rock");
        var changes = Merge(song, Winner(genre: "Jazz; Bebop"), confidence: 0.98, providers: 2);

        Assert.Equal("Jazz; Bebop", song.Genre);
        Assert.Contains(changes, c => c is { Field: "Genre", Applied: true });
    }

    [Fact]
    public void ResetEnrichment_ClearsTagsWithTheMatch()
    {
        var song = Song(genre: "House");
        song.Tags = ["swedish house", "House"];
        song.MatchedBy = "SpotifyAPI";
        song.EnrichmentStatus = EnrichmentStatus.Matched;

        song.ResetEnrichment();

        Assert.Null(song.Genre);
        Assert.Empty(song.Tags);
        Assert.Null(song.MatchedBy);
    }

    private static IReadOnlyList<MetadataMerger.FieldChange> Merge(
        SongMetadata song, EnrichmentProviderResult winner, double confidence, int providers)
        => MetadataMerger.ApplyMatch(song, winner, confidence, providers, AutoUpgrade, warningsJson: null);

    private static EnrichmentProviderResult Winner(string? genre)
        => new("Artist", "Artist", "Title", null, null, null, null, null, null, null,
            "TestProvider", 0.9, [], EnrichmentStatus.Matched, Genre: genre);

    private static SongMetadata Song(string? genre) => new()
    {
        OwnerUserId = MusicHoarder.Api.Auth.WellKnownUsers.OwnerId,
        SourcePath = "/x.flac",
        FileName = "x.flac",
        Extension = ".flac",
        FileSizeBytes = 1,
        LastModifiedUtc = DateTime.UtcNow,
        IndexedAtUtc = DateTime.UtcNow,
        Artist = "Artist",
        Title = "Title",
        Genre = genre,
        EnrichmentStatus = EnrichmentStatus.Pending,
    };
}