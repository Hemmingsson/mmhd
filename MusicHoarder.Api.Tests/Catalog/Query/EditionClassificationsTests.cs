using Microsoft.EntityFrameworkCore;
using MusicHoarder.Api.Catalog;
using MusicHoarder.Api.Catalog.Query;
using MusicHoarder.Api.Persistence;

namespace MusicHoarder.Api.Tests.Catalog.Query;

public class EditionClassificationsTests
{
    [Fact]
    public async Task Read_uses_GenresJson_and_release_style_joins()
    {
        await using var db = CatalogTestKit.NewContext();
        var now = DateTime.UtcNow;
        var techno = new CatalogStyle { Name = "Techno", NameKey = CatalogKeys.NameKey("Techno") };
        db.CatalogStyles.Add(techno);

        var release = new CatalogRelease
        {
            DiscogsId = 1545313,
            Title = "SAW",
            TitleKey = CatalogKeys.TitleKey("SAW"),
            GenresJson = """["Electronic","Hip-Hop"]""",
            FetchState = CatalogFetchState.Fetched,
            CreatedAtUtc = now,
        };
        db.CatalogReleases.Add(release);
        await db.SaveChangesAsync();

        db.CatalogReleaseStyles.Add(new CatalogReleaseStyle
        {
            ReleaseId = release.Id,
            StyleId = techno.Id,
            Sequence = 0,
        });
        await db.SaveChangesAsync();

        var detail = new CatalogReleaseDetailDto(
            release.Id, release.DiscogsId, release.Title, release.ArtistDisplay, release.Year,
            release.Released, release.Country, release.Status, release.Notes,
            release.FetchState.ToString(), null, null, null, null,
            ["Techno"], [], [], [], [], [], [], [], [], [], [], [],
            new CatalogOwnershipDto(0, 0));

        var read = await EditionClassifications.ReadAsync(db, release, detail, CancellationToken.None);

        var discogsGenres = read.Classifications.Where(c => c is { Source: "Discogs", Field: "genres" }).ToList();
        Assert.Equal(2, discogsGenres.Count);
        Assert.Contains(discogsGenres, c => c.Original == "Electronic" && c.GenreId == 5);
        Assert.Contains(discogsGenres, c => c.Original == "Hip-Hop" && c.Canonical == "Hip Hop" && c.GenreId == 8);
        Assert.Contains(read.Classifications, c => c is { Source: "Discogs", Field: "styles", Canonical: "Techno" });
    }
}