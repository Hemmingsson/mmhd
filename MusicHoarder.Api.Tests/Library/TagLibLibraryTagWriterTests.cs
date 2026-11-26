using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using MusicHoarder.Api.Composition;
using MusicHoarder.Api.Enrichment;
using MusicHoarder.Api.Library;
using MusicHoarder.Api.Persistence;

namespace MusicHoarder.Api.Tests.Library;

/// <summary>
/// Round-trips real audio files through <see cref="TagLibLibraryTagWriter"/> (TagLib hits the real
/// filesystem, so these use temp copies of the committed silent fixtures rather than MockFileSystem).
/// </summary>
public class TagLibLibraryTagWriterTests : IDisposable
{
    private static readonly string FixtureDir =
        Path.Combine(AppContext.BaseDirectory, "Fixtures");

    private readonly List<string> tempFiles = [];

    [Fact]
    public void Constructor_NullDiscogsLookup_ThrowsArgumentNullException()
    {
        Assert.Throws<ArgumentNullException>(() => new TagLibLibraryTagWriter(null!));
    }

    [Fact]
    public void DiRegistration_ResolvesTagLibLibraryTagWriter_WithDiscogsGenreLookup()
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["MusicEnricher:SourceDirectory"] = "/source",
                ["MusicEnricher:DestinationDirectory"] = "/dest",
            })
            .Build();
        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(config);
        services.AddLogging();
        services.AddMusicHoarderServices();

        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();

        var writer = scope.ServiceProvider.GetRequiredService<ILibraryTagWriter>();
        var lookup = scope.ServiceProvider.GetRequiredService<DiscogsGenreLookup>();

        Assert.IsType<TagLibLibraryTagWriter>(writer);
        Assert.NotNull(lookup);
    }

    [Fact]
    public async Task DiscogsMatch_TwoTracksSameAlbumMbid_HitsLookupAndHttpOnce()
    {
        var path1 = CopyFixture("silence.flac");
        var path2 = CopyFixture("silence.flac");
        var mbid = Guid.NewGuid();
        var track1 = BasicSong();
        track1.Title = "Track 1";
        track1.TrackNumber = 1;
        track1.Genre = "Electronic";
        track1.EnrichmentStatus = EnrichmentStatus.Matched;
        track1.MusicBrainzReleaseId = mbid.ToString();

        var track2 = BasicSong();
        track2.Title = "Track 2";
        track2.TrackNumber = 2;
        track2.Genre = "Electronic";
        track2.EnrichmentStatus = EnrichmentStatus.Matched;
        track2.MusicBrainzReleaseId = mbid.ToString();

        var mb = new StubMusicBrainz { DiscogsId = "777" };
        var httpCalls = 0;
        var payload = JsonSerializer.Serialize(new
        {
            id = 777L,
            title = track1.Album,
            artists = new[] { new { name = track1.AlbumArtist } },
            genres = new[] { "Electronic" },
            styles = new[] { "Dub Techno" },
            formats = Array.Empty<object>(),
        });
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var lookup = new DiscogsGenreLookup(
            mb,
            new HttpClient(new CountingJsonHandler(payload, () => httpCalls++))
            {
                BaseAddress = new Uri("https://api.discogs.com/"),
            },
            cache,
            NullLogger<DiscogsGenreLookup>.Instance,
            TimeProvider.System);
        var writer = new TagLibLibraryTagWriter(lookup);

        await writer.WriteTagsAsync(path1, track1, Identity(track1));
        await writer.WriteTagsAsync(path2, track2, Identity(track2));

        Assert.Equal(1, mb.Calls);
        Assert.Equal(1, httpCalls);
        foreach (var path in new[] { path1, path2 })
        {
            using var file = TagLib.File.Create(path);
            var xiph = (TagLib.Ogg.XiphComment)file.GetTag(TagLib.TagTypes.Xiph);
            Assert.Equal(["777"], xiph.GetField("DISCOGS_RELEASE_ID"));
            Assert.Equal(["Dub Techno"], xiph.GetField("DISCOGS_ALBUM_STYLE"));
            Assert.Equal(["Electronic", "Dub Techno"], file.Tag.Genres);
        }
    }

    [Fact]
    public async Task DiscogsMatch_WritesIdsAndMergesGenresIntoFileOnly()
    {
        var path = CopyFixture("silence.flac");
        var song = BasicSong();
        song.Genre = "Electronic; Ambient";
        song.EnrichmentStatus = EnrichmentStatus.Matched;
        var mbid = Guid.NewGuid();
        song.MusicBrainzReleaseId = mbid.ToString();
        var writer = new TagLibLibraryTagWriter(CachedLookup(mbid, new DiscogsReleaseForTags(
            123, song.Album!, [new(song.AlbumArtist!)], ["electronic"], ["Dub Techno"], [])));

        await writer.WriteTagsAsync(path, song, Identity(song));
        await writer.WriteTagsAsync(path, song, Identity(song));

        using var file = TagLib.File.Create(path);
        var xiph = (TagLib.Ogg.XiphComment)file.GetTag(TagLib.TagTypes.Xiph);
        Assert.Equal(["123"], xiph.GetField("DISCOGS_RELEASE_ID"));
        Assert.Equal(["electronic"], xiph.GetField("DISCOGS_ALBUM_GENRE"));
        Assert.Equal(["Dub Techno"], xiph.GetField("DISCOGS_ALBUM_STYLE"));
        Assert.Equal(["Electronic", "Ambient", "Dub Techno"], file.Tag.Genres);
        Assert.Equal("Electronic; Ambient", song.Genre);
    }

    [Fact]
    public async Task DiscogsMismatch_WritesNothingAndClearsStaleTags()
    {
        var path = CopyFixture("silence.flac");
        var song = BasicSong();
        song.Genre = "Electronic; Ambient";
        song.EnrichmentStatus = EnrichmentStatus.Matched;
        var mbid = Guid.NewGuid();
        song.MusicBrainzReleaseId = mbid.ToString();

        // Seed stale Discogs tags from a previous match, then rewrite with a mismatched release.
        using (var seed = TagLib.File.Create(path))
        {
            var seedXiph = (TagLib.Ogg.XiphComment)seed.GetTag(TagLib.TagTypes.Xiph, true);
            seedXiph.SetField("DISCOGS_RELEASE_ID", "999");
            seedXiph.SetField("DISCOGS_ALBUM_GENRE", "Techno");
            seedXiph.SetField("DISCOGS_ALBUM_STYLE", "Minimal");
            seed.Save();
        }

        var writer = new TagLibLibraryTagWriter(CachedLookup(mbid, new DiscogsReleaseForTags(
            123, "Other edition", [new(song.AlbumArtist!)], ["electronic"], ["Dub Techno"], [])));
        await writer.WriteTagsAsync(path, song, Identity(song));

        using var file = TagLib.File.Create(path);
        var xiph = (TagLib.Ogg.XiphComment)file.GetTag(TagLib.TagTypes.Xiph);
        Assert.Empty(xiph.GetField("DISCOGS_RELEASE_ID"));
        Assert.Empty(xiph.GetField("DISCOGS_ALBUM_GENRE"));
        Assert.Empty(xiph.GetField("DISCOGS_ALBUM_STYLE"));
        Assert.Equal(["Electronic", "Ambient"], file.Tag.Genres);
        Assert.Equal("Electronic; Ambient", song.Genre);
    }

    [Fact]
    public async Task DiscogsCompilation_WritesIdsButDoesNotMergeGenres()
    {
        var path = CopyFixture("silence.flac");
        var song = BasicSong();
        song.Genre = "Electronic; Ambient";
        song.IsCompilation = true;
        song.EnrichmentStatus = EnrichmentStatus.Matched;
        var mbid = Guid.NewGuid();
        song.MusicBrainzReleaseId = mbid.ToString();
        var writer = new TagLibLibraryTagWriter(CachedLookup(mbid, new DiscogsReleaseForTags(
            123, song.Album!, [new("Various")], ["electronic"], ["Dub Techno"], [new(["Compilation"])])));

        await writer.WriteTagsAsync(path, song, Identity(song));

        using var file = TagLib.File.Create(path);
        var xiph = (TagLib.Ogg.XiphComment)file.GetTag(TagLib.TagTypes.Xiph);
        Assert.Equal(["123"], xiph.GetField("DISCOGS_RELEASE_ID"));
        Assert.Equal(["electronic"], xiph.GetField("DISCOGS_ALBUM_GENRE"));
        Assert.Equal(["Dub Techno"], xiph.GetField("DISCOGS_ALBUM_STYLE"));
        Assert.Equal(["Electronic", "Ambient"], file.Tag.Genres);
        Assert.Equal("Electronic; Ambient", song.Genre);
    }

    [Fact]
    public async Task DiscogsNullRelease_ClearsStaleTags()
    {
        var path = CopyFixture("silence.flac");
        var song = BasicSong();
        song.EnrichmentStatus = EnrichmentStatus.Matched;
        var mbid = Guid.NewGuid();
        song.MusicBrainzReleaseId = mbid.ToString();

        using (var seed = TagLib.File.Create(path))
        {
            var seedXiph = (TagLib.Ogg.XiphComment)seed.GetTag(TagLib.TagTypes.Xiph, true);
            seedXiph.SetField("DISCOGS_RELEASE_ID", "999");
            seedXiph.SetField("DISCOGS_ALBUM_GENRE", "Techno");
            seedXiph.SetField("DISCOGS_ALBUM_STYLE", "Minimal");
            seed.Save();
        }

        // Cached null release — the writer must clear the stale fields.
        await new TagLibLibraryTagWriter(CachedLookup(mbid, null)).WriteTagsAsync(path, song, Identity(song));

        using var file = TagLib.File.Create(path);
        var xiph = (TagLib.Ogg.XiphComment)file.GetTag(TagLib.TagTypes.Xiph);
        Assert.Empty(xiph.GetField("DISCOGS_RELEASE_ID"));
        Assert.Empty(xiph.GetField("DISCOGS_ALBUM_GENRE"));
        Assert.Empty(xiph.GetField("DISCOGS_ALBUM_STYLE"));
    }

    private sealed class StubMusicBrainz : IMusicBrainzWebService
    {
        public string? DiscogsId { get; set; }
        public int Calls { get; private set; }

        public Task<string?> DiscogsReleaseIdAsync(Guid release, CancellationToken ct)
        {
            Calls++;
            return Task.FromResult(DiscogsId);
        }

        public Task<MusicBrainzRecording?> LookupByRecordingIdAsync(string mbid, CancellationToken ct = default)
            => Task.FromResult<MusicBrainzRecording?>(null);
        public Task<MusicBrainzRecording?> LookupByIsrcAsync(string isrc, CancellationToken ct = default)
            => Task.FromResult<MusicBrainzRecording?>(null);
        public Task<IReadOnlyList<MusicBrainzRecording>> SearchAsync(
            string artist, string title, int limit, string? album = null, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<MusicBrainzRecording>>([]);
        public Task<IReadOnlyList<MusicBrainzRecording>> SearchFreeTextAsync(
            string query, int limit, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<MusicBrainzRecording>>([]);
        public Task<MusicBrainzRelease?> LookupReleaseAsync(string releaseId, CancellationToken ct = default)
            => Task.FromResult<MusicBrainzRelease?>(null);
        public Task<IReadOnlyList<MusicBrainzReleaseSearchResult>> SearchReleasesAsync(
            string artist, string album, int limit, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<MusicBrainzReleaseSearchResult>>([]);
    }

    private sealed class CountingJsonHandler(string json, Action onSend) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            onSend();
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json"),
            });
        }
    }

    private static DiscogsGenreLookup CachedLookup(Guid mbid, DiscogsReleaseForTags? release)
    {
        var cache = new MemoryCache(new MemoryCacheOptions());
        cache.Set($"discogs-release:{mbid:D}", new DiscogsGenreLookup.CacheEntry(release));
        return new DiscogsGenreLookup(null!, null!, cache, NullLogger<DiscogsGenreLookup>.Instance, TimeProvider.System);
    }

    private static TagLibLibraryTagWriter WriterWithoutDiscogs() =>
        new(new DiscogsGenreLookup(null!, null!, new MemoryCache(new MemoryCacheOptions()),
            NullLogger<DiscogsGenreLookup>.Instance, TimeProvider.System));

    [Fact]
    public async Task WriteTags_Mp3_ForcesId3v24()
    {
        var path = CopyFixture("silence.mp3");
        var song = BasicSong();
        await WriterWithoutDiscogs().WriteTagsAsync(path, song, Identity(song));

        using var file = TagLib.File.Create(path);
        var id3 = (TagLib.Id3v2.Tag)file.GetTag(TagLib.TagTypes.Id3v2);
        Assert.Equal(4, id3.Version);
    }

    [Fact]
    public async Task WriteTags_Mp3_WritesMultiValueArtistsAndCleanAlbumArtist()
    {
        var path = CopyFixture("silence.mp3");
        var song = BasicSong();
        song.Artist = "Alice feat. Bob";
        song.Artists = "Alice; Bob";
        song.AlbumArtist = "Alice";

        await WriterWithoutDiscogs().WriteTagsAsync(path, song, Identity(song));

        using var file = TagLib.File.Create(path);
        var id3 = (TagLib.Id3v2.Tag)file.GetTag(TagLib.TagTypes.Id3v2);

        var artists = TagLib.Id3v2.UserTextInformationFrame.Get(id3, "ARTISTS", false);
        Assert.NotNull(artists);
        Assert.Equal(["Alice", "Bob"], artists!.Text);

        // The album-artist must stay the bare primary so the album never fragments.
        Assert.Equal(["Alice"], file.Tag.AlbumArtists);
        // The display artist keeps the full "feat." credit.
        Assert.Equal("Alice feat. Bob", file.Tag.JoinedPerformers);
    }

    [Fact]
    public async Task WriteTags_CombinedCreditWithoutDiscreteArtists_WritesNoArtistsFrame()
    {
        // A combined display credit must NEVER land in ARTISTS as one value — that cements a fake
        // merged artist ("21 Savage, Travis Scott & Metro Boomin") in Navidrome and defeats its own
        // separator heuristics on the singular ARTIST. No discrete data → no ARTISTS frame.
        var path = CopyFixture("silence.mp3");
        var song = BasicSong();
        song.Artist = "21 Savage, Travis Scott & Metro Boomin";
        song.Artists = null;

        await WriterWithoutDiscogs().WriteTagsAsync(path, song, Identity(song));

        using var file = TagLib.File.Create(path);
        var id3 = (TagLib.Id3v2.Tag)file.GetTag(TagLib.TagTypes.Id3v2);
        Assert.Null(TagLib.Id3v2.UserTextInformationFrame.Get(id3, "ARTISTS", false));
        // The display credit still goes out, as a single value.
        Assert.Equal(["21 Savage, Travis Scott & Metro Boomin"], file.Tag.Performers);
    }

    [Fact]
    public async Task WriteTags_SemicolonCreditWithoutDiscreteArtists_SplitsArtistsAndHumanizesDisplay()
    {
        // ';' is the one safe fallback delimiter (AcoustID-style join). The discrete values feed
        // ARTISTS; the singular ARTIST becomes a single humanized display credit, not a
        // multi-valued TPE1.
        var path = CopyFixture("silence.mp3");
        var song = BasicSong();
        song.Artist = "Alice; Bob; Carol";
        song.Artists = null;

        await WriterWithoutDiscogs().WriteTagsAsync(path, song, Identity(song));

        using var file = TagLib.File.Create(path);
        var id3 = (TagLib.Id3v2.Tag)file.GetTag(TagLib.TagTypes.Id3v2);
        var artists = TagLib.Id3v2.UserTextInformationFrame.Get(id3, "ARTISTS", false);
        Assert.NotNull(artists);
        Assert.Equal(["Alice", "Bob", "Carol"], artists!.Text);
        Assert.Equal(["Alice, Bob & Carol"], file.Tag.Performers);
    }

    [Fact]
    public async Task WriteTags_AlignedArtistMbids_WrittenMultiValued()
    {
        var path = CopyFixture("silence.mp3");
        var song = BasicSong();
        song.Artist = "Alice & Bob";
        song.Artists = "Alice; Bob";
        song.ArtistMusicBrainzIds = "mbid-a; mbid-b";

        await WriterWithoutDiscogs().WriteTagsAsync(path, song, Identity(song));

        using var file = TagLib.File.Create(path);
        var id3 = (TagLib.Id3v2.Tag)file.GetTag(TagLib.TagTypes.Id3v2);
        var ids = TagLib.Id3v2.UserTextInformationFrame.Get(id3, "MusicBrainz Artist Id", false);
        Assert.NotNull(ids);
        Assert.Equal(["mbid-a", "mbid-b"], ids!.Text);
    }

    [Fact]
    public async Task WriteTags_Flac_AlignedArtistMbids_WrittenMultiValued()
    {
        var path = CopyFixture("silence.flac");
        var song = BasicSong();
        song.Artists = "Alice; Bob";
        song.ArtistMusicBrainzIds = "mbid-a; mbid-b";

        await WriterWithoutDiscogs().WriteTagsAsync(path, song, Identity(song));

        using var file = TagLib.File.Create(path);
        var xiph = (TagLib.Ogg.XiphComment)file.GetTag(TagLib.TagTypes.Xiph);
        Assert.Equal(["mbid-a", "mbid-b"], xiph.GetField("MUSICBRAINZ_ARTISTID"));
    }

    [Fact]
    public async Task WriteTags_MisalignedArtistMbids_FallBackToFirstIdOnly()
    {
        // Three ids against two artists can't be paired up — a misaligned plural is worse than a
        // partial single, so only the first id (the generic Picard slot) goes out.
        var path = CopyFixture("silence.mp3");
        var song = BasicSong();
        song.Artists = "Alice; Bob";
        song.ArtistMusicBrainzIds = "mbid-a; mbid-b; mbid-c";

        await WriterWithoutDiscogs().WriteTagsAsync(path, song, Identity(song));

        using var file = TagLib.File.Create(path);
        var id3 = (TagLib.Id3v2.Tag)file.GetTag(TagLib.TagTypes.Id3v2);
        var ids = TagLib.Id3v2.UserTextInformationFrame.Get(id3, "MusicBrainz Artist Id", false);
        Assert.NotNull(ids);
        Assert.Equal(["mbid-a"], ids!.Text);
    }

    [Fact]
    public async Task WriteTags_Mp3_WritesMusicBrainzIdsInCorrectSlots()
    {
        var path = CopyFixture("silence.mp3");
        var song = BasicSong();
        song.MusicBrainzId = "rec-111";              // recording id
        song.MusicBrainzReleaseId = "rel-222";
        song.MusicBrainzReleaseGroupId = "rg-333";
        song.AlbumArtistMusicBrainzId = "aa-444";

        await WriterWithoutDiscogs().WriteTagsAsync(path, song, Identity(song));

        using var file = TagLib.File.Create(path);
        var tag = file.Tag;
        // Gotcha: MusicBrainzTrackId is the RECORDING id field.
        Assert.Equal("rec-111", tag.MusicBrainzTrackId);
        Assert.Equal("rel-222", tag.MusicBrainzReleaseId);
        Assert.Equal("rg-333", tag.MusicBrainzReleaseGroupId);
        Assert.Equal("aa-444", tag.MusicBrainzReleaseArtistId);
    }

    [Fact]
    public async Task WriteTags_Mp3_Compilation_SetsVariousArtistsAndTcmp()
    {
        var path = CopyFixture("silence.mp3");
        var song = BasicSong();
        song.Artist = "Some Performer";
        song.AlbumArtist = "Some Performer";
        song.IsCompilation = true;

        await WriterWithoutDiscogs().WriteTagsAsync(path, song, Identity(song));

        using var file = TagLib.File.Create(path);
        var id3 = (TagLib.Id3v2.Tag)file.GetTag(TagLib.TagTypes.Id3v2);

        Assert.Equal(["Various Artists"], file.Tag.AlbumArtists);
        Assert.Equal("89ad4ac3-39f7-470e-963a-56509c546377", file.Tag.MusicBrainzReleaseArtistId);

        var tcmp = TagLib.Id3v2.TextInformationFrame.Get(id3, "TCMP", false);
        Assert.NotNull(tcmp);
        Assert.Equal(["1"], tcmp!.Text);
    }

    [Fact]
    public async Task WriteTags_Mp3_WritesDiscAndTrackTotals()
    {
        var path = CopyFixture("silence.mp3");
        var song = BasicSong();
        song.TrackNumber = 5;
        song.TotalTracks = 12;
        song.DiscNumber = 2;
        song.TotalDiscs = 2;

        await WriterWithoutDiscogs().WriteTagsAsync(path, song, Identity(song));

        using var file = TagLib.File.Create(path);
        Assert.Equal(5u, file.Tag.Track);
        Assert.Equal(12u, file.Tag.TrackCount);
        Assert.Equal(2u, file.Tag.Disc);
        Assert.Equal(2u, file.Tag.DiscCount);
    }

    [Fact]
    public async Task WriteTags_EmbedsSyncedLyrics_PreferredOverPlain()
    {
        // Lyrics present on the row at build time must land in the file — together with the
        // lyrics-wait build gate and the rebuild-on-lyrics-change interceptor, this closes the
        // "built file missing the lyrics the DB holds" race for good.
        var path = CopyFixture("silence.mp3");
        var song = BasicSong();
        song.SyncedLyrics = "[00:01.00] first line";
        song.PlainLyrics = "first line";

        await WriterWithoutDiscogs().WriteTagsAsync(path, song, Identity(song));

        using var file = TagLib.File.Create(path);
        Assert.Equal("[00:01.00] first line", file.Tag.Lyrics);
    }

    [Fact]
    public async Task WriteTags_EmbedsPlainLyrics_WhenNoSyncedLyrics()
    {
        var path = CopyFixture("silence.mp3");
        var song = BasicSong();
        song.PlainLyrics = "just the plain text";

        await WriterWithoutDiscogs().WriteTagsAsync(path, song, Identity(song));

        using var file = TagLib.File.Create(path);
        Assert.Equal("just the plain text", file.Tag.Lyrics);
    }

    [Fact]
    public async Task WriteTags_Flac_WritesMultiValueArtistsAndReleaseType()
    {
        var path = CopyFixture("silence.flac");
        var song = BasicSong();
        song.Artists = "Alice; Bob";
        song.ReleaseTypes = "album; compilation";

        await WriterWithoutDiscogs().WriteTagsAsync(path, song, Identity(song));

        using var file = TagLib.File.Create(path);
        var xiph = (TagLib.Ogg.XiphComment)file.GetTag(TagLib.TagTypes.Xiph);

        Assert.Equal(["Alice", "Bob"], xiph.GetField("ARTISTS"));
        Assert.Equal(["album", "compilation"], xiph.GetField("RELEASETYPE"));
    }

    [Fact]
    public async Task WriteTags_Flac_WritesDescriptiveMetadata()
    {
        var path = CopyFixture("silence.flac");
        var song = BasicSong();
        song.Genre = "Hip Hop; Rap";
        song.Composer = "J. Doe";
        song.Copyright = "© 2019 Def Jam";
        song.ArtistSort = "Artist, An";
        song.AlbumArtistSort = "Artist, An";
        song.Label = "Def Jam";
        song.CatalogNumber = "CAT-1";
        song.Upc = "00602577";
        song.ReleaseDate = "2019-03-15";
        song.OriginalReleaseDate = "2018";

        await WriterWithoutDiscogs().WriteTagsAsync(path, song, Identity(song));

        using var file = TagLib.File.Create(path);
        var xiph = (TagLib.Ogg.XiphComment)file.GetTag(TagLib.TagTypes.Xiph);

        Assert.Equal(["Hip Hop"], file.Tag.Genres); // "Rap" aliases to "Hip Hop" in discogs-taxonomy.json and deduplicates
        Assert.Equal(["J. Doe"], file.Tag.Composers);
        Assert.Equal("© 2019 Def Jam", file.Tag.Copyright);
        Assert.Equal(["Def Jam"], xiph.GetField("LABEL"));
        Assert.Equal(["CAT-1"], xiph.GetField("CATALOGNUMBER"));
        Assert.Equal(["00602577"], xiph.GetField("BARCODE"));
        Assert.Equal(["2019-03-15"], xiph.GetField("DATE"));
        Assert.Equal(["2018"], xiph.GetField("ORIGINALDATE"));
        Assert.Equal(["Artist, An"], xiph.GetField("ARTISTSORT"));
        Assert.Equal(["Artist, An"], xiph.GetField("ALBUMARTISTSORT"));
    }

    [Fact]
    public async Task WriteTags_Mp3_PreservesEmbeddedPicture()
    {
        // Embedded art must survive the build: the byte-copy keeps it and the tag writer never
        // touches tag.Pictures, so TagLib's re-save leaves the picture intact. This locks that in.
        var path = CopyFixture("silence.mp3");
        var pngBytes = new byte[] { 0x89, 0x50, 0x4E, 0x47, 1, 2, 3, 4 };
        using (var seed = TagLib.File.Create(path))
        {
            seed.Tag.Pictures =
            [
                new TagLib.Picture(new TagLib.ByteVector(pngBytes))
                {
                    MimeType = "image/png",
                    Type = TagLib.PictureType.FrontCover,
                }
            ];
            seed.Save();
        }

        await WriterWithoutDiscogs().WriteTagsAsync(path, BasicSong(), Identity(BasicSong()));

        using var file = TagLib.File.Create(path);
        var picture = Assert.Single(file.Tag.Pictures);
        Assert.Equal(pngBytes, picture.Data.Data);
    }

    [Fact]
    public async Task WriteTags_Flac_DoesNotCreateId3Tag()
    {
        var path = CopyFixture("silence.flac");
        await WriterWithoutDiscogs().WriteTagsAsync(path, BasicSong(), Identity(BasicSong()));

        using var file = TagLib.File.Create(path);
        // ID3-on-FLAC is non-spec and breaks some players; we must never create one.
        Assert.Null(file.GetTag(TagLib.TagTypes.Id3v2));
    }

    [Fact]
    public async Task WriteTags_UsesAlbumIdentityForAlbumFields_NotSongRow()
    {
        // The whole point of reconciliation: album-IDENTITY tags come from the shared identity, while
        // track-level tags still come from the song. A song that enriched to a different release must
        // be written with the album's elected identity so the on-disk album stays together.
        var path = CopyFixture("silence.mp3");
        var song = BasicSong();
        song.Album = "Song Album";
        song.Year = 1999;
        song.MusicBrainzReleaseId = "rel-song";
        song.MusicBrainzReleaseGroupId = "rg-song";
        // Track-level fields that must survive from the song:
        song.Title = "Track Title";
        song.TrackNumber = 7;
        song.DiscNumber = 1;
        song.Isrc = "USABC1234567";
        song.MusicBrainzId = "rec-song";

        var identity = new AlbumIdentity(
            Album: "Album Album",
            AlbumArtist: "Album Artist",
            Year: 2001,
            IsCompilation: false,
            TotalDiscs: 1,
            ReleaseTypePrimary: "album",
            ReleaseTypes: "album",
            MusicBrainzReleaseId: "rel-album",
            MusicBrainzReleaseGroupId: "rg-album",
            AlbumArtistMusicBrainzId: "aa-album");

        await WriterWithoutDiscogs().WriteTagsAsync(path, song, identity);

        using var file = TagLib.File.Create(path);
        var tag = file.Tag;
        // Album identity wins for album-level fields.
        Assert.Equal("Album Album", tag.Album);
        Assert.Equal(2001u, tag.Year);
        Assert.Equal("rel-album", tag.MusicBrainzReleaseId);
        Assert.Equal("rg-album", tag.MusicBrainzReleaseGroupId);
        Assert.Equal("aa-album", tag.MusicBrainzReleaseArtistId);
        // Track-level fields still come straight from the song.
        Assert.Equal("Track Title", tag.Title);
        Assert.Equal(7u, tag.Track);
        Assert.Equal("USABC1234567", tag.ISRC);
        Assert.Equal("rec-song", tag.MusicBrainzTrackId);
    }

    [Fact]
    public async Task WriteTags_Compilation_DrivenByAlbumIdentity_NotSong()
    {
        // A single mis-enriched track (IsCompilation=false on the row) is still written as Various
        // Artists when the elected album identity says the album is a compilation.
        var path = CopyFixture("silence.mp3");
        var song = BasicSong();
        song.Artist = "Some Performer";
        song.AlbumArtist = "Some Performer";
        song.IsCompilation = false;

        var identity = AlbumIdentity.FromSong(song) with { IsCompilation = true };

        await WriterWithoutDiscogs().WriteTagsAsync(path, song, identity);

        using var file = TagLib.File.Create(path);
        var id3 = (TagLib.Id3v2.Tag)file.GetTag(TagLib.TagTypes.Id3v2);
        Assert.Equal(["Various Artists"], file.Tag.AlbumArtists);
        var tcmp = TagLib.Id3v2.TextInformationFrame.Get(id3, "TCMP", false);
        Assert.NotNull(tcmp);
        Assert.Equal(["1"], tcmp!.Text);
    }

    [Fact]
    public async Task WriteTags_M4a_WritesMultiValueArtistsDashAtom()
    {
        var path = CopyFixture("silence.m4a");
        var song = BasicSong();
        song.Extension = ".m4a";
        song.Artists = "Alice; Bob";

        await WriterWithoutDiscogs().WriteTagsAsync(path, song, Identity(song));

        using var file = TagLib.File.Create(path);
        var apple = (TagLib.Mpeg4.AppleTag)file.GetTag(TagLib.TagTypes.Apple);
        Assert.Equal(["Alice", "Bob"], apple.GetDashBoxes("com.apple.iTunes", "ARTISTS"));
    }

    [Fact]
    public async Task WriteTags_M4a_Retag_EmptyArtists_DoesNotThrowAndClearsAtom()
    {
        // Regression for #239: TagLibSharp's AppleTag.SetDashBoxes indexes datastring[0] when the
        // ARTISTS dash atom already exists, so re-tagging an M4A with an empty artists[] (a combined
        // display credit with no discrete list) threw IndexOutOfRangeException and aborted the build.
        var path = CopyFixture("silence.m4a");
        var writer = WriterWithoutDiscogs();

        var first = BasicSong();
        first.Extension = ".m4a";
        first.Artist = "Alice & Bob";
        first.Artists = "Alice; Bob";
        await writer.WriteTagsAsync(path, first, Identity(first));

        var second = BasicSong();
        second.Extension = ".m4a";
        second.Artist = "21 Savage, Travis Scott & Metro Boomin"; // combined credit, no discrete list
        second.Artists = null;

        await writer.WriteTagsAsync(path, second, Identity(second)); // must not throw

        using var file = TagLib.File.Create(path);
        var apple = (TagLib.Mpeg4.AppleTag)file.GetTag(TagLib.TagTypes.Apple);
        // Empty values clear the stale atom, mirroring the ID3/Xiph branches.
        Assert.Null(apple.GetDashBoxes("com.apple.iTunes", "ARTISTS"));
        // The single display credit still lands.
        Assert.Equal(["21 Savage, Travis Scott & Metro Boomin"], file.Tag.Performers);
    }

    [Fact]
    public async Task WriteTags_Opus_WritesXiphComment()
    {
        var path = CopyFixture("silence.opus");
        var song = BasicSong();
        song.Extension = ".opus";

        await WriterWithoutDiscogs().WriteTagsAsync(path, song, Identity(song));

        using var file = TagLib.File.Create(path);
        Assert.Equal("A Title", file.Tag.Title);
        Assert.Equal(["An Artist"], file.Tag.AlbumArtists);
    }

    [Fact]
    public async Task WriteTags_OpusWithoutCommentHeader_ThrowsUnreadableAudioFile()
    {
        // A malformed Ogg Opus: the OpusTags comment-header page is missing, which is what an
        // incomplete or mangled download looks like (ffmpeg rejects the same file). TagLib builds its
        // Xiph comment from a null packet and surfaces "Value cannot be null. (Parameter 'data')" —
        // a message that says nothing about the file. The writer must translate that into a file-level
        // failure, which is the builder's signal to quarantine instead of re-copying broken bytes.
        var path = CopyFixture("silence.opus");
        StripOpusCommentPage(path);
        var song = BasicSong();
        song.Extension = ".opus";

        var ex = await Assert.ThrowsAsync<UnreadableAudioFileException>(
            () => WriterWithoutDiscogs().WriteTagsAsync(path, song, Identity(song)));

        Assert.Equal(path, ex.Path);
        Assert.Contains("Not a readable audio file", ex.Message, StringComparison.Ordinal);
    }

    /// <summary>Removes the whole Ogg page carrying the file's OpusTags comment header.</summary>
    private static void StripOpusCommentPage(string path)
    {
        var data = File.ReadAllBytes(path);
        var tags = Find(data, "OpusTags"u8, 0);
        Assert.True(tags > 0, "fixture should carry an OpusTags header");

        var pageStarts = new List<int>();
        for (var i = Find(data, "OggS"u8, 0); i >= 0; i = Find(data, "OggS"u8, i + 4))
        {
            pageStarts.Add(i);
        }

        var pageStart = pageStarts.Last(p => p < tags);
        var nextPage = pageStarts.First(p => p > tags);
        File.WriteAllBytes(path, [.. data[..pageStart], .. data[nextPage..]]);
    }

    private static int Find(byte[] data, ReadOnlySpan<byte> needle, int start)
    {
        var index = data.AsSpan(start).IndexOf(needle);
        return index < 0 ? -1 : start + index;
    }

    // The identity that mirrors a song's own album fields — what reconciliation produces for a
    // single-member album, so existing per-song assertions hold unchanged.
    private static AlbumIdentity Identity(SongMetadata song) => AlbumIdentity.FromSong(song);

    private static SongMetadata BasicSong() => new()
    {
        OwnerUserId = MusicHoarder.Api.Auth.WellKnownUsers.OwnerId,
        SourcePath = "/source/song",
        FileSizeBytes = 1,
        FileName = "song",
        Extension = ".mp3",
        LastModifiedUtc = DateTime.UtcNow,
        IndexedAtUtc = DateTime.UtcNow,
        Title = "A Title",
        Album = "An Album",
        Artist = "An Artist",
        AlbumArtist = "An Artist",
        Year = 2020,
        TrackNumber = 1,
    };

    private string CopyFixture(string fixtureName)
    {
        var source = Path.Combine(FixtureDir, fixtureName);
        var dest = Path.Combine(
            Path.GetTempPath(),
            $"mh-tagtest-{Guid.NewGuid():N}{Path.GetExtension(fixtureName)}");
        File.Copy(source, dest, overwrite: true);
        tempFiles.Add(dest);
        return dest;
    }

    public void Dispose()
    {
        foreach (var f in tempFiles)
        {
            try { File.Delete(f); } catch { /* best effort */ }
        }
    }
}
