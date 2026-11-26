using MusicHoarder.Api.Metadata;

namespace MusicHoarder.Api.Tests.Metadata;

public class DiscogsGenreIdsTests
{
    [Fact]
    public void GenreIds_follow_taxonomy_genres_order()
    {
        Assert.Equal(15, DiscogsGenres.GenreIds.Count);
        Assert.Equal(5, DiscogsGenres.GenreIds["Electronic"]);
        Assert.Equal(8, DiscogsGenres.GenreIds["Hip Hop"]);
        Assert.Equal(14, DiscogsGenres.GenreIds["Rock"]);
        Assert.Equal(DiscogsGenres.GenreIds.Values.OrderBy(v => v).ToArray(),
            Enumerable.Range(1, 15).ToArray());
    }
}