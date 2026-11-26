using Microsoft.EntityFrameworkCore;
using MusicHoarder.Api.Catalog.Identity;
using MusicHoarder.Api.Discogs;
using MusicHoarder.Api.Enrichment;
using MusicHoarder.Api.Options;
using MusicHoarder.Api.Persistence;
using MusicHoarder.Api.Tests.Auth;

namespace MusicHoarder.Api.Tests.Catalog.Identity;

/// <summary>
/// Name search must never auto-accept (<c>CatalogIdentityMethod.NameSearch</c> comment). Proof matches
/// <see cref="Artists.ArtistDiscography.ProvesIdentity"/> — album-fill downloads are not evidence.
/// </summary>
public class CatalogIdentityNameSearchTests
{
    [Fact]
    public async Task ResolveArtist_NameSearchWithOwnedAlbumProof_NeverAutoAccepts()
    {
        await using var db = NewDb();
        var owner = TestUsers.OwnerId;
        AddSong(db, owner, "Daft Punk", "Discovery", "Digital Love");
        await db.SaveChangesAsync();

        const long discogsId = 45;
        var discogs = NameSearchDiscogs(discogsId, "Daft Punk",
            [new DiscogsArtistReleaseEntry(1, "master", "Discovery", Format: "Album")]);
        var sut = CreateSut(db, new FakeMusicBrainz(), discogs);

        var view = await sut.ResolveArtistAsync(owner, "Daft Punk", runId: null, dryRun: false);

        Assert.Null(view.Accepted);
        Assert.DoesNotContain(await db.CatalogIdentityDecisions.ToListAsync(),
            d => d.Status == CatalogIdentityStatus.AutoAccepted);
        var hit = Assert.Single(view.Candidates);
        Assert.Equal(discogsId, hit.DiscogsId);
        Assert.Equal(nameof(CatalogIdentityMethod.NameSearch), hit.Method);
        Assert.Equal(nameof(CatalogIdentityStatus.Candidate), hit.Status);
    }

    [Fact]
    public async Task ResolveArtist_AlbumFillMatch_IsNotProof_AndStaysUnaccepted()
    {
        await using var db = NewDb();
        var owner = TestUsers.OwnerId;
        var fill = AddSong(db, owner, "Daft Punk", "Discovery", "Digital Love");
        fill.AcquisitionIntent = SongAcquisitionIntent.AlbumFill;
        await db.SaveChangesAsync();

        var discogs = NameSearchDiscogs(45, "Daft Punk",
            [new DiscogsArtistReleaseEntry(1, "master", "Discovery", Format: "Album")]);
        var sut = CreateSut(db, new FakeMusicBrainz(), discogs);

        var view = await sut.ResolveArtistAsync(owner, "Daft Punk", runId: null, dryRun: false);

        Assert.Null(view.Accepted);
        var candidate = Assert.Single(view.Candidates);
        Assert.True(candidate.Confidence < 0.9);
    }

    [Fact]
    public async Task ResolveArtist_OnlyAlbumFillEvidence_DoesNotAutoAcceptSameNameStranger()
    {
        await using var db = NewDb();
        var owner = TestUsers.OwnerId;
        var owned = AddSong(db, owner, "Daft Punk", "Homework", "Da Funk");
        var fill = AddSong(db, owner, "Daft Punk", "Discovery", "Aerodynamic");
        fill.AcquisitionIntent = SongAcquisitionIntent.AlbumFill;
        await db.SaveChangesAsync();

        // Stranger's catalog lists "Discovery" (only owned via album fill) and "Random".
        const long strangerId = 99;
        var discogs = NameSearchDiscogs(strangerId, "Daft Punk",
        [
            new DiscogsArtistReleaseEntry(1, "master", "Discovery", Format: "Album"),
            new DiscogsArtistReleaseEntry(2, "master", "Random", Format: "Album"),
        ]);
        var sut = CreateSut(db, new FakeMusicBrainz(), discogs);

        var view = await sut.ResolveArtistAsync(owner, "Daft Punk", runId: null, dryRun: false);

        Assert.Null(view.Accepted);
        Assert.DoesNotContain(view.Candidates, c => c.Confidence >= 0.92);
        _ = owned;
    }

    [Fact]
    public async Task ResolveArtist_CommonTitleGreatestHits_WithoutExplicitOwnership_DoesNotAutoAccept()
    {
        await using var db = NewDb();
        var owner = TestUsers.OwnerId;
        // Owner has one real album — not "Greatest Hits".
        AddSong(db, owner, "Nirvana", "Nevermind", "Lithium");
        await db.SaveChangesAsync();

        const long wrongId = 125246;
        var discogs = NameSearchDiscogs(wrongId, "Nirvana",
            [new DiscogsArtistReleaseEntry(10, "master", "Greatest Hits", Format: "Album")]);
        var sut = CreateSut(db, new FakeMusicBrainz(), discogs);

        var view = await sut.ResolveArtistAsync(owner, "Nirvana", runId: null, dryRun: false);

        Assert.Null(view.Accepted);
        Assert.DoesNotContain(await db.CatalogIdentityDecisions.ToListAsync(),
            d => d.Method == CatalogIdentityMethod.NameSearch && d.Status == CatalogIdentityStatus.AutoAccepted);
    }

    private static FakeIdentityDiscogsClient NameSearchDiscogs(
        long discogsId, string name, IReadOnlyList<DiscogsArtistReleaseEntry> releases) => new()
    {
        IsAuthenticated = true,
        SearchHandler = q => string.Equals(q.Type, "artist", StringComparison.OrdinalIgnoreCase)
            ? new DiscogsPage<DiscogsSearchResult>(
                new DiscogsPagination(1, 1, 25, 1),
                [new DiscogsSearchResult(discogsId, "artist", name)])
            : new DiscogsPage<DiscogsSearchResult>(new DiscogsPagination(1, 1, 25, 0), []),
        ArtistReleases =
        {
            [discogsId] = new DiscogsPage<DiscogsArtistReleaseEntry>(
                new DiscogsPagination(1, 1, 100, releases.Count), releases),
        },
    };

    private static CatalogIdentityService CreateSut(MusicHoarderDbContext db, FakeMusicBrainz mb, FakeIdentityDiscogsClient discogs) =>
        new(db, discogs, new FakeCatalogFetcher(), mb,
            Microsoft.Extensions.Options.Options.Create(new DiscogsOptions { AutoAcceptConfidence = 0.9 }));

    private static MusicHoarderDbContext NewDb() =>
        new(new DbContextOptionsBuilder<MusicHoarderDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString("N"))
            .Options);

    private static SongMetadata AddSong(MusicHoarderDbContext db, Guid owner, string albumArtist, string album, string title)
    {
        var song = new SongMetadata
        {
            OwnerUserId = owner,
            SourcePath = $"/src/{owner:N}/{albumArtist}/{album}/{title}.flac",
            FileName = $"{title}.flac",
            Extension = ".flac",
            FileSizeBytes = 1,
            LastModifiedUtc = DateTime.UtcNow,
            IndexedAtUtc = DateTime.UtcNow,
            Title = title,
            Artist = albumArtist,
            AlbumArtist = albumArtist,
            Album = album,
            EnrichmentStatus = EnrichmentStatus.Matched,
        };
        db.Songs.Add(song);
        return song;
    }
}