using MusicHoarder.Api.Metadata;

namespace MusicHoarder.Api.Tests.Metadata;

public class DiscogsGenresTests
{
    [Theory]
    [InlineData("Ambient / Experimental / Jungle / Lo-fi / Techno, ambient", "Ambient; Experimental; Jungle; Lo-Fi; Techno")]
    [InlineData("RnB / Swing | Funk/Soul; Folk, World, & Country, Funk, Soul", "RnB/Swing; Funk / Soul; Folk, World, & Country; Funk; Soul")]
    [InlineData("Hip-Hop; rap / DNB; house.png", "Hip Hop; Drum n Bass")]
    [InlineData("analog jam; anythinggoes; art.jpeg", null)]
    public void Normalize_canonicalizes_vocabulary_and_includes_broad_genres(string raw, string? expected) =>
        Assert.Equal(expected, DiscogsGenres.Normalize(raw));

    [Theory]
    [InlineData("Rock", "Rock")]
    [InlineData("Rock; House", "Rock; House")]
    [InlineData("Electronic; Ambient", "Electronic; Ambient")]
    [InlineData("Vaporwave", "Vaporwave")]
    [InlineData("Pop; Indie Pop", "Pop; Indie Pop")]
    public void Normalize_preserves_broad_genres_and_curated_free_text(string raw, string expected) =>
        Assert.Equal(expected, DiscogsGenres.Normalize(raw));

    [Theory]
    [InlineData("Rock", new string[0])]
    [InlineData("Rock; House", new[] { "House" })]
    [InlineData("Electronic; Ambient", new[] { "Ambient" })]
    public void Tags_keeps_styles_without_broad_genres(string raw, string[] expected) =>
        Assert.Equal(expected, DiscogsGenres.Tags(raw));
}
