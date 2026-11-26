using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using MusicHoarder.Api.Artists;
using MusicHoarder.Api.Deezer;
using MusicHoarder.Api.Enrichment;
using MusicHoarder.Api.Matching;
using MusicHoarder.Api.Options;
using MusicHoarder.Api.Persistence;
using MusicHoarder.Api.Spotify;

namespace MusicHoarder.Api.Catalog.Joint;

public static class JointSources
{
    public const string Spotify = "spotify";
    public const string Deezer = "deezer";

    public static bool IsKnown(string? source) => source is Spotify or Deezer;
}

/// <summary>
/// One release a streaming catalog lists for the artist. <see cref="EditionIds"/> are the provider's own
/// album ids for every edition grouped into this release (Deezer or Spotify) so "Get" can queue it in-app.
/// </summary>
public sealed record JointReleaseDto(
    string Key,
    string Kind,
    string Title,
    int? Year,
    string? CoverUrl,
    bool Owned,
    IReadOnlyList<string> EditionIds);

/// <summary>
/// One provider's section of the joint artist page. <see cref="Status"/> is <c>ok</c>, <c>unmatched</c>
/// (the catalog has no artist this page can prove is the one), <c>disabled</c> (switched off or no
/// credentials: the page hides the section) or <c>failed</c> (the provider could not be read; the other
/// sections are unaffected because each source is its own request).
/// </summary>
public sealed record JointSectionDto(
    string Source,
    string Status,
    string? MatchedName,
    string? MatchedId,
    IReadOnlyList<JointReleaseDto> Releases,
    string? Message = null)
{
    public static JointSectionDto Of(string source, string status, string? message = null) =>
        new(source, status, null, null, [], message);
}

/// <summary>
/// The ad-hoc match behind the joint artist page: for an artist that may not be in the library, finds
/// the same artist in Spotify and Deezer and lists the releases each catalog holds. A failure of one
/// provider is a <c>failed</c> section, never an exception, so the page still shows the others.
/// </summary>
public sealed class CatalogJointArtistService(
    MusicHoarderDbContext db,
    IDeezerCatalogService deezer,
    ISpotifyCatalogSearchService spotify,
    ISpotifyAppCredentialsProvider spotifyCredentials,
    IOptions<MusicEnricherOptions> options)
{
    private const int MaxHomonymCandidates = 5;
    private static readonly TimeSpan DefaultSourceTimeout = TimeSpan.FromSeconds(25);

    internal TimeSpan SourceTimeout { get; init; } = DefaultSourceTimeout;

    public async Task<JointSectionDto> BuildAsync(string source, string artistName, CancellationToken ct, int? artistId = null)
    {
        var hasDisambiguatorInName = CatalogKeys.HasDisambiguator(artistName);
        var cleanName = CatalogKeys.StripDisambiguator(artistName);
        var artistKey = TitleNormalizer.NormalizeArtistKey(cleanName);
        if (artistKey.Length == 0)
            return JointSectionDto.Of(source, "unmatched");

        if (source == JointSources.Deezer && !options.Value.EnableDeezerProvider)
            return JointSectionDto.Of(JointSources.Deezer, "disabled");
        if (source == JointSources.Spotify && !options.Value.EnableSpotifyApiProvider)
            return JointSectionDto.Of(JointSources.Spotify, "disabled");
        if (!JointSources.IsKnown(source))
            return JointSectionDto.Of(source, "disabled");

        var context = await ResolveArtistContextAsync(
            source, artistName.Trim(), cleanName, artistKey, hasDisambiguatorInName, artistId, ct);

        using var budget = CancellationTokenSource.CreateLinkedTokenSource(ct);
        budget.CancelAfter(SourceTimeout);
        try
        {
            return source switch
            {
                JointSources.Deezer => await DeezerAsync(context, budget.Token, ct),
                JointSources.Spotify => await SpotifyAsync(context, budget.Token, ct),
                _ => JointSectionDto.Of(source, "disabled"),
            };
        }
        catch (Exception ex) when (ex is ProviderRateLimitedException or HttpRequestException
            or OperationCanceledException or InvalidOperationException or JsonException)
        {
            if (ct.IsCancellationRequested) throw;
            return JointSectionDto.Of(source, "failed", "This source could not be read right now.");
        }
    }

    private async Task<JointSectionDto> DeezerAsync(ArtistContext ctx, CancellationToken providerCt, CancellationToken dbCt)
    {
        if (!string.IsNullOrWhiteSpace(ctx.StoredExternalId))
        {
            var directListing = await deezer.GetArtistReleasesAsync(ctx.StoredExternalId, providerCt);
            if (directListing is null)
                return JointSectionDto.Of(JointSources.Deezer, "failed", "The release list could not be read.");
            return await BuildDeezerOkAsync(ctx.CleanName, ctx.CleanName, ctx.StoredExternalId, directListing, dbCt);
        }

        var candidates = await deezer.SearchArtistCandidatesAsync(ctx.CleanName, providerCt);
        var matches = candidates
            .Where(c => !string.IsNullOrWhiteSpace(c.Id) && TitleNormalizer.NormalizeArtistKey(c.Name) == ctx.ArtistKey)
            .DistinctBy(c => c.Id, StringComparer.Ordinal)
            .OrderByDescending(c => c.Fans)
            .ToList();
        if (matches.Count == 0) return JointSectionDto.Of(JointSources.Deezer, "unmatched");

        DeezerArtistCandidate? chosen = null;
        IReadOnlyList<DeezerArtistRelease>? listing = null;

        if (!ctx.IsDisambiguated && matches.Count == 1)
        {
            chosen = matches[0];
            listing = await deezer.GetArtistReleasesAsync(chosen.Id!, providerCt);
            if (listing is null)
                return JointSectionDto.Of(JointSources.Deezer, "failed", "The release list could not be read.");
        }
        else
        {
            var discogsTitles = await DiscogsTitleKeysAsync(ctx.Artist, dbCt);
            if (discogsTitles.Count == 0)
                return JointSectionDto.Of(JointSources.Deezer, "unmatched");

            var bestOverlap = 0;
            var anySucceeded = false;
            var bestIsAmbiguous = false;
            foreach (var candidate in matches.Take(MaxHomonymCandidates))
            {
                var candidateListing = await deezer.GetArtistReleasesAsync(candidate.Id!, providerCt);
                if (candidateListing is null) continue;
                anySucceeded = true;

                var overlap = CountTitleOverlap(candidateListing.Select(r => r.Title), discogsTitles);
                if (overlap > bestOverlap)
                {
                    bestOverlap = overlap;
                    chosen = candidate;
                    listing = candidateListing;
                    bestIsAmbiguous = false;
                }
                else if (overlap > 0 && overlap == bestOverlap)
                {
                    bestIsAmbiguous = true;
                }
            }

            if (!anySucceeded)
                return JointSectionDto.Of(JointSources.Deezer, "failed", "The release list could not be read.");
            if (chosen is null || listing is null || bestIsAmbiguous)
                return JointSectionDto.Of(JointSources.Deezer, "unmatched");
        }

        return await BuildDeezerOkAsync(ctx.CleanName, chosen.Name ?? ctx.CleanName, chosen.Id!, listing, dbCt);
    }

    private async Task<JointSectionDto> BuildDeezerOkAsync(
        string artistName, string matchedName, string matchedId,
        IReadOnlyList<DeezerArtistRelease> listing, CancellationToken dbCt)
    {
        var owned = await OwnedAlbumKeysAsync(artistName, dbCt);
        var releases = ArtistDiscography.Group(listing)
            .Select(r => new JointReleaseDto(r.Key, ArtistDiscography.WireKind(r.Kind), r.Title, r.ReleaseDate?.Year,
                r.CoverUrl, owned.Contains(TitleNormalizer.NormalizeForSearch(r.Title)), r.EditionIds))
            .ToList();
        return new JointSectionDto(JointSources.Deezer, "ok", matchedName, matchedId, releases);
    }

    private async Task<JointSectionDto> SpotifyAsync(ArtistContext ctx, CancellationToken providerCt, CancellationToken dbCt)
    {
        var (clientId, clientSecret) = await spotifyCredentials.ResolveAsync(providerCt);
        if (string.IsNullOrWhiteSpace(clientId) || string.IsNullOrWhiteSpace(clientSecret))
            return JointSectionDto.Of(JointSources.Spotify, "disabled");

        if (!string.IsNullOrWhiteSpace(ctx.StoredExternalId))
        {
            var directAlbums = await spotify.GetArtistAlbumsAsync(clientId, clientSecret, ctx.StoredExternalId, providerCt);
            if (directAlbums is null)
                return JointSectionDto.Of(JointSources.Spotify, "failed", "This source could not be read right now.");

            var directName = directAlbums
                .SelectMany(a => a.Artists)
                .FirstOrDefault(n => TitleNormalizer.NormalizeArtistKey(n) == ctx.ArtistKey)
                ?? ctx.CleanName;
            return await BuildSpotifyOkAsync(ctx.CleanName, directName, ctx.StoredExternalId, directAlbums, dbCt);
        }

        var candidates = await spotify.SearchArtistsAsync(clientId, clientSecret, ctx.CleanName, providerCt);
        if (candidates is null)
            return JointSectionDto.Of(JointSources.Spotify, "failed", "This source could not be read right now.");

        var matches = candidates
            .Where(c => !string.IsNullOrWhiteSpace(c.Id) && TitleNormalizer.NormalizeArtistKey(c.Name) == ctx.ArtistKey)
            .DistinctBy(c => c.Id, StringComparer.Ordinal)
            .OrderByDescending(c => c.Followers)
            .ToList();
        if (matches.Count == 0) return JointSectionDto.Of(JointSources.Spotify, "unmatched");

        SpotifyArtistSearchHit? chosen = null;
        IReadOnlyList<SpotifyArtistAlbum>? albums = null;

        if (!ctx.IsDisambiguated && matches.Count == 1)
        {
            chosen = matches[0];
            albums = await spotify.GetArtistAlbumsAsync(clientId, clientSecret, chosen.Id, providerCt);
            if (albums is null)
                return JointSectionDto.Of(JointSources.Spotify, "failed", "This source could not be read right now.");
        }
        else
        {
            var discogsTitles = await DiscogsTitleKeysAsync(ctx.Artist, dbCt);
            if (discogsTitles.Count == 0)
                return JointSectionDto.Of(JointSources.Spotify, "unmatched");

            var bestOverlap = 0;
            var anySucceeded = false;
            var bestIsAmbiguous = false;
            foreach (var candidate in matches.Take(MaxHomonymCandidates))
            {
                var candidateAlbums = await spotify.GetArtistAlbumsAsync(clientId, clientSecret, candidate.Id, providerCt);
                if (candidateAlbums is null) continue;
                anySucceeded = true;

                var overlap = CountTitleOverlap(candidateAlbums.Select(a => a.Name), discogsTitles);
                if (overlap > bestOverlap)
                {
                    bestOverlap = overlap;
                    chosen = candidate;
                    albums = candidateAlbums;
                    bestIsAmbiguous = false;
                }
                else if (overlap > 0 && overlap == bestOverlap)
                {
                    bestIsAmbiguous = true;
                }
            }

            if (!anySucceeded)
                return JointSectionDto.Of(JointSources.Spotify, "failed", "This source could not be read right now.");
            if (chosen is null || albums is null || bestIsAmbiguous)
                return JointSectionDto.Of(JointSources.Spotify, "unmatched");
        }

        return await BuildSpotifyOkAsync(ctx.CleanName, chosen.Name ?? ctx.CleanName, chosen.Id, albums, dbCt);
    }

    private async Task<JointSectionDto> BuildSpotifyOkAsync(
        string artistName, string matchedName, string matchedId,
        IReadOnlyList<SpotifyArtistAlbum> albums, CancellationToken dbCt)
    {
        var owned = await OwnedAlbumKeysAsync(artistName, dbCt);
        var releases = albums
            .Where(a => !string.IsNullOrWhiteSpace(a.Name))
            .GroupBy(a => ArtistDiscography.ReleaseKey(KindOf(a.AlbumType), a.Name!))
            .Select(g =>
            {
                var ordered = g
                    .OrderBy(a => string.IsNullOrWhiteSpace(a.ReleaseDate) ? 1 : 0)
                    .ThenBy(a => a.ReleaseDate, StringComparer.Ordinal)
                    .ThenBy(a => a.Name!.Length)
                    .ToList();
                var first = ordered[0];
                var kind = ArtistDiscography.WireKind(KindOf(first.AlbumType));
                var cover = first.ImageUrl ?? ordered.Select(a => a.ImageUrl).FirstOrDefault(u => !string.IsNullOrWhiteSpace(u));
                var titleKey = TitleNormalizer.NormalizeForSearch(first.Name);
                return new JointReleaseDto(g.Key, kind, first.Name!, YearOf(first.ReleaseDate),
                    cover, titleKey.Length > 0 && owned.Contains(titleKey),
                    ordered.Select(a => a.Id).Distinct(StringComparer.Ordinal).ToList());
            })
            .OrderByDescending(r => r.Year ?? 0)
            .ThenBy(r => r.Title, StringComparer.OrdinalIgnoreCase)
            .ToList();
        return new JointSectionDto(JointSources.Spotify, "ok", matchedName, matchedId, releases);
    }

    private sealed record ArtistContext(
        CatalogArtist? Artist,
        string CleanName,
        string ArtistKey,
        bool IsDisambiguated,
        string? StoredExternalId);

    private async Task<ArtistContext> ResolveArtistContextAsync(
        string source, string rawName, string cleanName, string artistKey,
        bool hasDisambiguatorInName, int? artistId, CancellationToken ct)
    {
        CatalogArtist? artist = null;
        if (artistId is int id)
        {
            artist = await db.CatalogArtists.AsNoTracking().FirstOrDefaultAsync(a => a.Id == id, ct);
        }
        else
        {
            var byRawName = await db.CatalogArtists.AsNoTracking()
                .Where(a => a.Name == rawName)
                .Take(2)
                .ToListAsync(ct);
            if (byRawName.Count == 1)
            {
                artist = byRawName[0];
            }
            else if (!hasDisambiguatorInName)
            {
                var byKey = await db.CatalogArtists.AsNoTracking()
                    .Where(a => a.NameKey == artistKey)
                    .Take(2)
                    .ToListAsync(ct);
                if (byKey.Count == 1)
                    artist = byKey[0];
            }
        }

        var isDisambiguated = hasDisambiguatorInName;
        if (!isDisambiguated && artist is not null)
        {
            isDisambiguated = CatalogKeys.HasDisambiguator(artist.Name)
                || await HasDisambiguatorInSnapshotAsync(artist.DiscogsId, ct)
                || await db.CatalogArtists.AsNoTracking().CountAsync(a => a.NameKey == artist.NameKey, ct) > 1;
        }

        string? storedExternalId = null;
        if (artist is not null)
        {
            storedExternalId = await db.CatalogExternalIds.AsNoTracking()
                .Where(e => e.EntityKind == CatalogEntityKind.Artist
                            && e.EntityId == artist.Id
                            && e.Provider.ToLower() == source)
                .Select(e => e.ExternalId)
                .FirstOrDefaultAsync(ct);
        }

        return new ArtistContext(artist, cleanName, artistKey, isDisambiguated, storedExternalId);
    }

    private async Task<bool> HasDisambiguatorInSnapshotAsync(long discogsId, CancellationToken ct)
    {
        var payload = await db.CatalogRawSnapshots.AsNoTracking()
            .Where(s => s.ResourceKind == "artist" && s.DiscogsId == discogsId)
            .OrderByDescending(s => s.FetchedAtUtc)
            .Select(s => s.PayloadJson)
            .FirstOrDefaultAsync(ct);
        if (string.IsNullOrWhiteSpace(payload)) return false;

        try
        {
            using var doc = JsonDocument.Parse(payload);
            if (doc.RootElement.ValueKind == JsonValueKind.Object &&
                doc.RootElement.TryGetProperty("name", out var nameEl) &&
                nameEl.ValueKind == JsonValueKind.String)
            {
                return CatalogKeys.HasDisambiguator(nameEl.GetString());
            }
        }
        catch (JsonException)
        {
            // Ignore malformed snapshots; treat as unknown.
        }

        return false;
    }

    private async Task<HashSet<string>> DiscogsTitleKeysAsync(CatalogArtist? artist, CancellationToken ct)
    {
        if (artist is null) return [];

        var discographyTitles = await db.CatalogDiscographyEntries.AsNoTracking()
            .Where(e => e.OwnerKind == CatalogDiscographyOwner.Artist && e.OwnerId == artist.Id)
            .Select(e => new
            {
                MasterTitle = e.Master != null ? e.Master.Title : null,
                ReleaseTitle = e.Release != null ? e.Release.Title : null,
            })
            .ToListAsync(ct);

        var creditTitles = await db.CatalogCredits.AsNoTracking()
            .Where(c => c.ArtistDiscogsId == artist.DiscogsId && c.Kind == CatalogCreditKind.Main)
            .Select(c => c.Release.Title)
            .ToListAsync(ct);

        var keys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in discographyTitles)
        {
            AddNormalizedTitle(keys, entry.MasterTitle);
            AddNormalizedTitle(keys, entry.ReleaseTitle);
        }
        foreach (var title in creditTitles)
            AddNormalizedTitle(keys, title);

        return keys;
    }

    private static void AddNormalizedTitle(HashSet<string> keys, string? title)
    {
        var key = TitleNormalizer.NormalizeForSearch(title);
        if (key.Length > 0) keys.Add(key);
    }

    private static int CountTitleOverlap(IEnumerable<string?> titles, HashSet<string> discogsTitles)
    {
        var matched = new HashSet<string>(StringComparer.Ordinal);
        foreach (var title in titles)
        {
            var key = TitleNormalizer.NormalizeForSearch(title);
            if (key.Length > 0 && discogsTitles.Contains(key))
                matched.Add(key);
        }
        return matched.Count;
    }

    public static ArtistReleaseKinds KindOf(string? albumType) => albumType?.Trim().ToLowerInvariant() switch
    {
        "single" => ArtistReleaseKinds.Single,
        "compilation" => ArtistReleaseKinds.Compilation,
        _ => ArtistReleaseKinds.Album,
    };

    private static int? YearOf(string? date) =>
        date is { Length: >= 4 } && int.TryParse(date.AsSpan(0, 4), out var y) ? y : null;

    private async Task<HashSet<string>> OwnedAlbumKeysAsync(string artistName, CancellationToken ct)
    {
        var songs = await ArtistSongs.LoadAsync(db.Songs, artistName, ct);
        return songs
            .Where(s => !string.IsNullOrWhiteSpace(s.Album))
            .Select(s => TitleNormalizer.NormalizeForSearch(s.Album))
            .Where(k => k.Length > 0)
            .ToHashSet(StringComparer.Ordinal);
    }
}
