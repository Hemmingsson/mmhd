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
        IMemoryCache cache, CancellationToken ct)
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
        profile = profile with {
            Image = Web(profile.Image) ?? (deezerUrl is null ? null : Web(link?.PictureUrl)),
            Links = profile.Links.Concat(deezerUrl is null ? [] : new[] { deezerUrl }).Distinct().ToArray()
        };
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(ct);
        budget.CancelAfter(TimeSpan.FromSeconds(8));
        foreach (var url in new[] { profile.DiscogsUrl, deezerUrl }.OfType<string>())
        {
            try
            {
                var fallback = await cache.GetOrCreateAsync($"artist-profile-mb:{url}", async entry => {
                    entry.AbsoluteExpirationRelativeToNow = TimeSpan.FromHours(12);
                    return await musicBrainz.ArtistProfileForUrlAsync(url, budget.Token);
                });
                if (fallback is null) continue;
                profile = MergeArtistProfile(profile, fallback);
                break;
            }
            catch (Exception ex) when (ex is HttpRequestException or ProviderRateLimitedException) { }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested) { }
        }
        return Results.Ok(profile);
    }

    internal static LibraryProfile MergeArtistProfile(LibraryProfile primary, MusicBrainzArtistProfile fallback) => primary with {
        Profile = string.IsNullOrWhiteSpace(primary.Profile) ? fallback.Description : primary.Profile,
        Country = string.IsNullOrWhiteSpace(primary.Country) ? fallback.Country : primary.Country,
        Variations = primary.Variations.Concat(fallback.Aliases).Distinct(StringComparer.OrdinalIgnoreCase).ToArray(),
        Links = primary.Links.Concat(fallback.Links).Append(fallback.Url).Select(Web).OfType<string>().Distinct().ToArray(),
        Groups = primary.Groups.Count > 0 ? primary.Groups : fallback.Relationships.Where(r => !r.IsMember)
            .Select(r => new ProfileLink(r.Name, r.Url)).ToArray(),
        Members = primary.Members?.Count > 0 ? primary.Members : fallback.Relationships.Where(r => r.IsMember)
            .Select(r => new ProfileLink(r.Name, r.Url)).ToArray()
    };
}
