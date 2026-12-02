using Microsoft.Extensions.Configuration;
using Microsoft.EntityFrameworkCore;
using MusicHoarder.Api.Tests.Persistence;
using MusicHoarder.Api.Catalog;
using MusicHoarder.Api.Enrichment;
using System.Text.Json;
using MusicHoarder.Api.Catalog.Query;
using MusicHoarder.Api.Catalog.Ingestion;
using MusicHoarder.Api.Discogs;
using MusicHoarder.Api.Tests.Catalog.Ingestion;
using MusicHoarder.Api.Persistence;

namespace MusicHoarder.Api.Tests.Catalog.Query;

public class EditionDetailTests
{
    private static CatalogIngestor Ingestor(MusicHoarderDbContext db) =>
        new(db, CatalogIngestionTestKit.Clock(), CatalogIngestionTestKit.Monitor(CatalogIngestionTestKit.Options()));

    [Fact]
    public async Task EditionLabelsStayWithEdition()
    {
        using var db = CatalogTestKit.NewContext();
        var ingestor = Ingestor(db);
        var query = new CatalogQueryService(db);
        var first = new DiscogsRelease(10, "Album", MasterId: 100, Genres: ["Electronica", "Local term"],
            Labels: [new(1, "First", "LP1", EntityTypeName: "Label"), new(2, "Second", "LP2", EntityTypeName: "Imprint")]);
        var second = first with { Id = 11, Labels = [new(3, "Third", "CD1", EntityTypeName: "Label")] };
        var lp = await ingestor.UpsertReleaseAsync(new(first, "{}"));
        await ingestor.UpsertReleaseAsync(new(first, "{}"));
        Assert.Equal(new int?[] {5, null}, lp.SourceGenres.OrderBy(g => g.Sequence).Select(g => g.GenreId));
        var cd = await ingestor.UpsertReleaseAsync(new(second, "{}"));
        Assert.Equal(["First:Label:LP1", "Second:Imprint:LP2"], (await query.GetReleaseAsync(lp.Id))!.Labels
            .Select(l => $"{l.Label.Name}:{l.EntityTypeName}:{l.CatalogNumber}"));
        Assert.Equal(["CD1"], (await query.GetReleaseAsync(cd.Id))!.Labels.Select(l => l.CatalogNumber));
    }

    [Fact]
    public async Task CreditsKeepPerformingIdentity()
    {
        using var db = CatalogTestKit.NewContext();
        var ingestor = Ingestor(db);
        var query = new CatalogQueryService(db);
        var performer = await ingestor.UpsertArtistAsync(CatalogIngestionTestKit.Document<DiscogsArtist>("artist-45-aphex-twin.json"));
        var edition = new DiscogsRelease(12, "Album", Artists:
            [new(45, performer.Name, Anv: "A. Twin"), new(46, "AFX"), new(47, "AFX")]);
        var row = await ingestor.UpsertReleaseAsync(new(edition, "{}"));
        var credits = (await query.GetReleaseAsync(row.Id))!.Artists;
        Assert.Equal([45L, 46L, 47L], credits.Select(c => c.Artist.DiscogsId));
        Assert.Equal("A. Twin", credits[0].Anv);
        Assert.Equal(3, credits.Select(c => c.Artist.Id).Distinct().Count());
        var artist = await query.GetArtistAsync(performer.Id);
        Assert.Contains(artist!.Aliases, a => a.Artist.Id == credits[1].Artist.Id);
    }

    [Fact]
    public async Task StylesReconcileAfterOldWriterRefresh()
    {
        using var db = CatalogTestKit.NewContext();
        await AssertStylesAfterOldWriterRefresh(db);
    }

    [PostgresFact]
    public async Task StylesReconcileAfterOldWriterRefreshOnPostgres()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        await using var db = database.NewContext();
        await AssertStylesAfterOldWriterRefresh(db);
    }

    private static async Task AssertStylesAfterOldWriterRefresh(MusicHoarderDbContext db)
    {
        // Old writers refresh joins + snapshot without touching SourceStyles. Cover array refresh,
        // empty array, styles:null, and omitted styles on an otherwise valid release object.
        (string PayloadJson, string[] ExpectedStyles, string[] JoinNames)[] refreshes =
        [
            (JsonSerializer.Serialize(new { id = 120, title = "Album", styles = new[] { "House", "Latest unknown" } }),
                ["House", "Latest unknown"], ["House", "Latest unknown"]),
            (JsonSerializer.Serialize(new { id = 121, title = "Album", styles = new[] { "Techno", "Latest unknown" } }),
                ["Techno", "Latest unknown"], ["Techno", "Latest unknown"]),
            (JsonSerializer.Serialize(new { id = 122, title = "Album", styles = Array.Empty<string>() }),
                [], []),
            (JsonSerializer.Serialize(new { id = 123, title = "Album", styles = (string[]?)null }),
                [], []),
            (JsonSerializer.Serialize(new { id = 124, title = "Album" }),
                [], []),
        ];
        for (var i = 0; i < refreshes.Length; i++)
        {
            var (payloadJson, expectedStyles, joinNames) = refreshes[i];
            var source = new DiscogsRelease(120 + i, "Album", Styles: ["Techno", "Old unknown"]);
            var row = await Ingestor(db).UpsertReleaseAsync(new(source,
                JsonSerializer.Serialize(new { id = source.Id, title = "Album", styles = source.Styles })));
            var original = (await new CatalogQueryService(db).GetReleaseAsync(row.Id))!;
            Assert.Equal(source.Styles, original.Classifications.Where(t => t.Field == "styles").Select(t => t.Original));

            // A rolled-back writer replaces normalized joins and the raw snapshot, but knows
            // nothing about SourceStyles. Include a refresh whose normalized joins do not change.
            db.CatalogReleaseStyles.RemoveRange(await db.CatalogReleaseStyles.Where(s => s.ReleaseId == row.Id).ToListAsync());
            await db.SaveChangesAsync();
            var sequence = 0;
            foreach (var name in joinNames.SelectMany(MusicHoarder.Api.Metadata.DiscogsGenres.Tags).Distinct())
            {
                var style = await db.CatalogStyles.SingleOrDefaultAsync(s => s.Name == name);
                if (style is null)
                {
                    style = new CatalogStyle { Name = name, NameKey = CatalogKeys.NameKey(name) };
                    db.CatalogStyles.Add(style);
                }
                db.CatalogReleaseStyles.Add(new CatalogReleaseStyle { ReleaseId = row.Id, Style = style, Sequence = sequence++ });
            }
            db.CatalogRawSnapshots.Add(new CatalogRawSnapshot
            {
                ResourceKind = "release", DiscogsId = source.Id, PayloadHash = $"old-writer-{i}",
                PayloadJson = payloadJson,
                FetchedAtUtc = row.FetchedAtUtc!.Value.AddMinutes(1)
            });
            await db.SaveChangesAsync();
            db.ChangeTracker.Clear();

            var detail = (await new CatalogQueryService(db).GetReleaseAsync(row.Id))!;
            Assert.Equal(expectedStyles, detail.Classifications.Where(t => t.Source == "Discogs" && t.Field == "styles")
                .Select(t => t.Original));
            Assert.Equal(source.Styles, (await db.CatalogReleases.SingleAsync(r => r.Id == row.Id)).SourceStyles);
        }
    }

    [Fact]
    public async Task ClassificationsReconcileLosslessly()
    {
        var options = CatalogTestKit.SharedOptions();
        using var owner = CatalogTestKit.ContextOn(options, CatalogTestKit.OwnerA);
        var release = CatalogTestKit.SeedDiscogsOnlyRelease(owner).Release;
        release.GenresJson = """["Electronica","Unknown genre"]""";
        var match = new EnrichmentProviderResult("Artist", null, "Title", null, null, null, null, null,
            null, "ISRC", "Deezer", 1, [], EnrichmentStatus.Matched, Genre: "Chicago House");
        owner.Songs.Add(new SongMetadata
        {
            OwnerUserId = CatalogTestKit.OwnerA, DiscogsReleaseId = release.DiscogsId, Artist = "Artist",
            Title = "Title", SourcePath = "fixture.flac", FileName = "fixture.flac", Extension = ".flac",
            FileSizeBytes = 1, LastModifiedUtc = DateTime.UtcNow, IndexedAtUtc = DateTime.UtcNow,
            Genre = "Rock;Legacy unknown", Tags = ["Other unknown"], ProviderAttempts = [
                new() { Provider = EnrichmentProvider.Deezer, Status = ProviderAttemptStatus.Matched,
                    MatchedDataJson = JsonSerializer.Serialize(match) }]
        });
        foreach (var id in new[] { CatalogTestKit.OwnerA, CatalogTestKit.OwnerB })
            owner.EditionPersonalTags.Add(new EditionPersonalTag { UserId = id, ReleaseId = release.Id, Term = id.ToString() });
        await owner.SaveChangesAsync();
        foreach (var id in new[] { CatalogTestKit.OwnerA, CatalogTestKit.OwnerB })
        {
            using var viewer = CatalogTestKit.ContextOn(options, id);
            var detail = (await new CatalogQueryService(viewer).GetReleaseAsync(release.Id))!;
            Assert.Equal([id.ToString()], detail.PersonalTags);
            Assert.Equal(id == CatalogTestKit.OwnerA, detail.Classifications.Any(t =>
                t.Source == "Deezer" && t.Original == "Chicago House" && t.Canonical == "House"));
            Assert.Equal(id == CatalogTestKit.OwnerA, detail.Classifications.Any(t =>
                t.Source == "Library" && t.Original == "Legacy unknown" && t.Kind == "unknown"));
            var config = new ConfigurationManager { ["Catalog:ReadEditionClassifications"] = "false" };
            var legacy = (await new CatalogQueryService(viewer, config).GetReleaseAsync(release.Id))!;
            Assert.Equal(detail.Styles, legacy.Styles);
            Assert.Empty(legacy.Classifications);
            Assert.Null(legacy.PersonalTags);
            Assert.Contains(detail.Classifications, t => t.Original == "Electronica" && t.GenreId == 5);
            Assert.Contains(detail.Classifications, t => t.Original == "Unknown genre" && t.Kind == "unknown");
            Assert.Contains(detail.Classifications, t => t.Original == "Dub Techno" && t.Kind == "style");
        }
    }
}
