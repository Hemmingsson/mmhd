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
/// ids (every Deezer edition of the release; the single Spotify album id) so "Get" can queue it in-app.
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
    public async Task<JointSectionDto> BuildAsync(string source, string artistName, CancellationToken ct)
    {
        var cleanName = CatalogKeys.StripDisambiguator(artistName);
        if (string.IsNullOrWhiteSpace(cleanName))
            return JointSectionDto.Of(source, "unmatched");

        try
        {
            return source switch
            {
                JointSources.Deezer => await DeezerAsync(cleanName, ct),
                JointSources.Spotify => await SpotifyAsync(cleanName, ct),
                _ => JointSectionDto.Of(source, "disabled"),
            };
        }
        catch (Exception ex) when (ex is ProviderRateLimitedException or HttpRequestException
            or OperationCanceledException or InvalidOperationException or System.Text.Json.JsonException)
        {
            if (ct.IsCancellationRequested) throw;
            return JointSectionDto.Of(source, "failed", "This source could not be read right now.");
        }
    }

    private async Task<JointSectionDto> DeezerAsync(string artistName, CancellationToken ct)
    {
        if (!options.Value.EnableDeezerProvider) return JointSectionDto.Of(JointSources.Deezer, "disabled");
        var key = TitleNormalizer.NormalizeForSearch(artistName);
        if (key.Length == 0) return JointSectionDto.Of(JointSources.Deezer, "unmatched");

        var candidates = await deezer.SearchArtistCandidatesAsync(artistName, ct);
        // A search always answers; only a candidate that is this artist by name is shown.
        var match = candidates
            .Where(c => !string.IsNullOrEmpty(c.Id) && TitleNormalizer.NormalizeForSearch(c.Name) == key)
            .OrderByDescending(c => c.Fans)
            .FirstOrDefault();
        if (match is null) return JointSectionDto.Of(JointSources.Deezer, "unmatched");

        var listing = await deezer.GetArtistReleasesAsync(match.Id!, ct);
        if (listing is null) return JointSectionDto.Of(JointSources.Deezer, "failed", "The release list could not be read.");

        var owned = await OwnedAlbumKeysAsync(artistName, ct);
        var releases = ArtistDiscography.Group(listing)
            .Select(r => new JointReleaseDto(r.Key, ArtistDiscography.WireKind(r.Kind), r.Title, r.ReleaseDate?.Year,
                r.CoverUrl, owned.Contains(TitleNormalizer.NormalizeForSearch(r.Title)), r.EditionIds))
            .ToList();
        return new JointSectionDto(JointSources.Deezer, "ok", match.Name, match.Id, releases);
    }

    private async Task<JointSectionDto> SpotifyAsync(string artistName, CancellationToken ct)
    {
        if (!options.Value.EnableSpotifyApiProvider) return JointSectionDto.Of(JointSources.Spotify, "disabled");
        var (clientId, clientSecret) = await spotifyCredentials.ResolveAsync(ct);
        if (string.IsNullOrWhiteSpace(clientId) || string.IsNullOrWhiteSpace(clientSecret))
            return JointSectionDto.Of(JointSources.Spotify, "disabled");

        var key = TitleNormalizer.NormalizeForSearch(artistName);
        if (key.Length == 0) return JointSectionDto.Of(JointSources.Spotify, "unmatched");

        var found = await spotify.SearchArtistAlbumsAsync(clientId, clientSecret, artistName, ct);
        if (found is null)
            return JointSectionDto.Of(JointSources.Spotify, "failed", "This source could not be read right now.");

        // Only albums crediting this artist by name; a search hit crediting someone else is not theirs.
        var theirs = found
            .Where(a => !string.IsNullOrWhiteSpace(a.Name)
                && a.Artists.Any(n => TitleNormalizer.NormalizeForSearch(n) == key))
            .ToList();
        if (theirs.Count == 0) return JointSectionDto.Of(JointSources.Spotify, "unmatched");

        var owned = await OwnedAlbumKeysAsync(artistName, ct);
        var releases = theirs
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
        return new JointSectionDto(JointSources.Spotify, "ok", theirs[0].Artists.First(n => TitleNormalizer.NormalizeForSearch(n) == key),
            null, releases);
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
