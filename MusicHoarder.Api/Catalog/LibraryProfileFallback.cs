using MusicHoarder.Api.Catalog.Selection;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using MusicHoarder.Api.Catalog.Query;
using MusicHoarder.Api.Discogs;
using MusicHoarder.Api.Enrichment;
using MusicHoarder.Api.Matching;
using MusicHoarder.Api.Persistence;

namespace MusicHoarder.Api.Catalog;

internal static partial class LibraryProfiles
{
    internal static async Task<IResult> GetAsync(string kind, string name, MusicHoarderDbContext db,
        ICatalogQueryService catalog, ICatalogIngestor ingestor, IDiscogsClient discogs, IMusicBrainzWebService musicBrainz,
        IMemoryCache cache, CancellationToken ct, IConfigurationSection? preferences = null)
    {
        var result = await GetDiscogsAsync(kind, name, db, catalog, ingestor, discogs, musicBrainz, cache, ct);
        if (kind != "artist" || ((IStatusCodeHttpResult)result).StatusCode == 400) return result;
        var profile = (result as IValueHttpResult)?.Value as LibraryProfile;
        var key = TitleNormalizer.NormalizeForSearch(name);
        var link = await db.ArtistCatalogLinks.AsNoTracking().FirstOrDefaultAsync(l => l.ArtistKey == key &&
            (l.Status == ArtistCatalogLinkStatus.Linked || l.Status == ArtistCatalogLinkStatus.Chosen), ct);
        var deezerUrl = long.TryParse(link?.DeezerArtistId, out var deezerId) && deezerId > 0
            ? $"https://www.deezer.com/artist/{deezerId}" : null;
        if (profile is null && deezerUrl is null) return result;
        profile ??= new(name.Trim(), null, null, null, null, null, [], [], [], [], null);
        var candidates = ProfileSelection.Discogs(profile).ToList();
        candidates.AddRange(ProfileSelection.Deezer(link, deezerUrl == null ? null : Web(link?.PictureUrl)));
        if (deezerUrl != null && !profile.Links.Contains(deezerUrl))
        {
            profile = ProfileSelection.Contribute(profile, "links", new("deezer", ProfileSelection.Version(deezerUrl),
                "only-source", link?.CheckedAtUtc));
            profile = profile with { Links = profile.Links.Append(deezerUrl).ToArray() };
        }
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(ct);
        budget.CancelAfter(TimeSpan.FromSeconds(8));
        foreach (var url in new[] { profile.DiscogsUrl, deezerUrl }.OfType<string>())
        {
            var observation = await MusicBrainzObservation<MusicBrainzArtistProfile>.ReadAsync($"artist-profile-mb:{url}",
                () => musicBrainz.ArtistProfileForUrlAsync(url, budget.Token), cache, ct);
            if (observation == null) continue;
            candidates.AddRange(ProfileSelection.MusicBrainz(observation));
            profile = MergeLists(profile, observation);
            break;
        }
        return Results.Ok(ProfileSelection.Apply(profile, candidates, preferences));
    }

    internal static LibraryProfile MergeLists(LibraryProfile primary, MusicBrainzObservation<MusicBrainzArtistProfile> observation)
    {
        var fallback = observation.Value;
        var merged = primary with {
            Variations = primary.Variations.Concat(fallback.Aliases).Distinct(StringComparer.OrdinalIgnoreCase).ToArray(),
            Links = primary.Links.Concat(fallback.Links).Append(fallback.Url).Select(Web).OfType<string>().Distinct().ToArray(),
            Groups = primary.Groups.Count > 0 ? primary.Groups : fallback.Relationships.Where(r => !r.IsMember)
                .Select(r => new ProfileLink(r.Name, r.Url)).ToArray(),
            Members = primary.Members?.Count > 0 ? primary.Members : fallback.Relationships.Where(r => r.IsMember)
                .Select(r => new ProfileLink(r.Name, r.Url)).ToArray()
        };
        if (merged.Variations.Except(primary.Variations, StringComparer.OrdinalIgnoreCase).Any())
            merged = ProfileSelection.Contribute(merged, "variations", observation.Evidence);
        if (merged.Links.Except(primary.Links).Any())
            merged = ProfileSelection.Contribute(merged, "links", observation.Evidence);
        if (merged.Groups.Count > primary.Groups.Count)
            merged = ProfileSelection.Contribute(merged, "groups", observation.Evidence);
        if (merged.Members!.Count > (primary.Members?.Count ?? 0))
            merged = ProfileSelection.Contribute(merged, "members", observation.Evidence);
        return merged;
    }
}
