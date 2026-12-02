using MusicHoarder.Api.Catalog.Selection;
using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using MusicHoarder.Api.Discogs;
using MusicHoarder.Api.Catalog.Query;
using MusicHoarder.Api.Persistence;
using MusicHoarder.Api.Enrichment;
using Microsoft.Extensions.Caching.Memory;

namespace MusicHoarder.Api.Catalog;

internal sealed record ProfileLink(string Name, string Url);
internal sealed record LibraryProfile(
    string Name, string? Profile, string? Country, string? RealName, string? Image,
    ProfileLink? Parent, IReadOnlyList<ProfileLink> Aliases, IReadOnlyList<ProfileLink> Groups,
    IReadOnlyList<string> Variations, IReadOnlyList<string> Links, string? DiscogsUrl, long? DiscogsId = null,
    int? CatalogId = null, IReadOnlyList<CatalogImageDto>? Images = null,
    IReadOnlyList<ProfileLink>? Members = null, IReadOnlyList<ProfileLink>? Sublabels = null,
    IReadOnlyDictionary<string, ProfileEvidence>? Selection = null);

internal static partial class LibraryProfiles
{
    // Older installations have MusicBrainz country/area and verified Discogs IDs outside the EF catalog.
    private static async Task<JsonElement?> StoredLabelAsync(MusicHoarderDbContext db, string name, CancellationToken ct)
    {
        if (!db.Database.IsNpgsql() || !await db.Database.SqlQueryRaw<bool>(
            """SELECT to_regclass('mh_label_profiles') IS NOT NULL AS "Value" """).SingleAsync(ct))
            return null;

        var json = await db.Database.SqlQuery<string>(
            $"""SELECT metadata::text AS "Value" FROM mh_label_profiles WHERE name_key = lower({name})""").FirstOrDefaultAsync(ct);
        return json is null ? null : JsonSerializer.Deserialize<JsonElement>(json);
    }

    private static string? Field(JsonElement? row, string key) =>
        row is { ValueKind: JsonValueKind.Object } obj && obj.TryGetProperty(key, out var value)
            && value.ValueKind is JsonValueKind.String or JsonValueKind.Number ? value.ToString() : null;

    private static string? Web(string? value) => Uri.TryCreate(value, UriKind.Absolute, out var u)
        && u.Scheme is "http" or "https" && u.UserInfo.Length == 0 ? u.AbsoluteUri : null;

    private static readonly Dictionary<string, string> CountryCodes = CultureInfo.GetCultures(CultureTypes.SpecificCultures)
        .Select(c => new RegionInfo(c.Name)).DistinctBy(region => region.EnglishName, StringComparer.OrdinalIgnoreCase)
        .ToDictionary(region => region.EnglishName, region => region.TwoLetterISORegionName, StringComparer.OrdinalIgnoreCase);

    // Accept an explicit location clause for the label. Touring, distribution and release markets aren't an origin.
    [GeneratedRegex(@"(?:^|[.!?]\s+|[\r\n]+)\s*(?:(?:[\p{L}-]+\s+){0,6}label(?:\s+[^.!?\r\n]{1,160}?\s+and)?\s+)?based in\s+([\p{L} '-]+)(?:,\s*(?:in the [\p{L}-]+ part of\s+)?([\p{L} '-]+))?\s*(?=[.!?\r\n]|$)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex BasedIn();

    internal static string? CountryFromProfile(string? profile)
    {
        if (string.IsNullOrWhiteSpace(profile)) return null;
        var countries = BasedIn().Matches(profile).Select(m => (m.Groups[2].Success ? m.Groups[2] : m.Groups[1]).Value.Trim())
            .Select(place => CountryCodes.GetValueOrDefault(place.StartsWith("the ", StringComparison.OrdinalIgnoreCase) ? place[4..] : place)).OfType<string>().Distinct().ToArray();
        return countries.Length == 1 ? countries[0] : null;
    }

    private static string? Portrait(IReadOnlyList<DiscogsImage>? images) => images?
        .OrderByDescending(i => i.Type == "primary").Select(i => Web(i.Uri) ?? Web(i.Uri150)).FirstOrDefault(i => i != null);

    private static ProfileLink[] Artists(IReadOnlyList<DiscogsArtistRef>? refs) =>
        (refs ?? []).Where(a => a.Id > 0 && !string.IsNullOrWhiteSpace(a.Name)).DistinctBy(a => a.Id)
            .Select(a => new ProfileLink(a.Name!, $"https://www.discogs.com/artist/{a.Id}")).ToArray();

    private static async Task<LibraryProfile> WithCatalogImagesAsync(LibraryProfile profile, CatalogEntityKind kind, string version,
        MusicHoarderDbContext db, CancellationToken ct)
    {
        var row = kind == CatalogEntityKind.Artist
            ? await db.CatalogArtists.Where(a => a.DiscogsId == profile.DiscogsId)
                .Select(a => new { a.Id, a.FetchedAtUtc, a.RefreshAfterUtc, a.FetchState }).SingleOrDefaultAsync(ct)
            : await db.CatalogLabels.Where(l => l.DiscogsId == profile.DiscogsId)
                .Select(l => new { l.Id, l.FetchedAtUtc, l.RefreshAfterUtc, l.FetchState }).SingleOrDefaultAsync(ct);
        if (row == null) return profile;
        var images = await db.CatalogImages.AsNoTracking()
            .Where(i => i.EntityKind == kind && i.EntityId == row.Id && i.Status != CatalogImageStatus.Retired)
            .OrderBy(i => i.Sequence).ToListAsync(ct);
        var fields = profile.Selection?.ToDictionary() ?? new Dictionary<string, ProfileEvidence>();
        var evidence = new ProfileEvidence("discogs", version, "only-source", row.FetchedAtUtc,
            row.FetchState != CatalogFetchState.Fetched || row.RefreshAfterUtc == null || row.RefreshAfterUtc <= DateTime.UtcNow, VersionKind: "raw-payload-sha256");
        void Record(string field, bool present)
        {
            if (present) fields.TryAdd(field, evidence);
        }
        Record("profile", !string.IsNullOrWhiteSpace(profile.Profile));
        Record("country", !string.IsNullOrWhiteSpace(profile.Country));
        Record("image", profile.Image != null);
        Record("images", images.Count > 0);
        Record("realName", !string.IsNullOrWhiteSpace(profile.RealName));
        Record("aliases", profile.Aliases.Count > 0);
        Record("groups", profile.Groups.Count > 0);
        Record("members", profile.Members?.Count > 0);
        Record("parent", profile.Parent != null);
        Record("sublabels", profile.Sublabels?.Count > 0);
        Record("variations", profile.Variations.Count > 0);
        Record("links", profile.Links.Count > 0);
        return profile with { CatalogId = row.Id, Images = images.Select(CatalogDtoMapper.MapImage).ToArray(), Selection = fields };
    }

    internal static long? UniqueExactId(DiscogsPage<DiscogsSearchResult> page, string kind, string name)
    {
        // A truncated result set or numbered homonym cannot establish identity.
        if (page.Pagination.Pages > 1) return null;
        var ids = page.Items.Where(r => r.Type == kind && r.Title != null &&
            CatalogKeys.NameKey(r.Title) == CatalogKeys.NameKey(name)).ToList();
        return ids.Count == 1 && string.Equals(ids[0].Title, name, StringComparison.OrdinalIgnoreCase)
            ? ids[0].Id : null;
    }

    internal static async Task<IResult> GetResolvedAsync(string kind, string name, MusicHoarderDbContext db,
        ICatalogQueryService catalog, ICatalogIngestor ingestor, IDiscogsClient discogs, IMusicBrainzWebService musicBrainz,
        IMemoryCache cache, ICatalogIdentityService identities, Auth.ICurrentUserAccessor user, CancellationToken ct,
        [Microsoft.AspNetCore.Mvc.FromServices] IConfiguration? configuration = null)
    {
        if (kind == "artist" && !string.IsNullOrWhiteSpace(name) && name.Length <= 512
            && await catalog.FindArtistForLibraryNameAsync(name, ct) == null)
        {
            try
            {
                await identities.ResolveArtistAsync(user.UserId, name, null, false, ct);
            }
            catch (Exception ex) when (ex is DiscogsApiException or ProviderRateLimitedException or HttpRequestException)
            {
                // A Discogs outage must not hide an already confirmed fallback profile.
            }
        }
        var result = await GetAsync(kind, name, db, catalog, ingestor, discogs, musicBrainz, cache, ct,
            configuration?.GetSection("Catalog:ProfileSelection"));
        return await ProfileLocks.ApplyAsync(result, kind, user.UserId, db, ct);
    }

    internal static async Task<IResult> GetDiscogsAsync(string kind, string name, MusicHoarderDbContext db,
        ICatalogQueryService catalog, ICatalogIngestor ingestor, IDiscogsClient discogs, IMusicBrainzWebService musicBrainz,
        IMemoryCache cache, CancellationToken ct)
    {
        name = name.Trim();
        if (kind is not ("artist" or "label") || name.Length is 0 or > 512) return Results.BadRequest();
        var stored = kind == "label" ? await StoredLabelAsync(db, name, ct) : null;
        var fallback = new LibraryProfile(name, Field(stored, "description"), Field(stored, "country"),
            null, null, null, [], [], [], [], Web(Field(stored, "discogsUrl")));
        long? id = long.TryParse(Field(stored, "discogsId"), out var labelId) ? labelId : null;
        var storedFields = new Dictionary<string, ProfileEvidence>();
        void Stored(string field, string? value, string source, CatalogResource? row = null)
        {
            if (string.IsNullOrWhiteSpace(value)) return;
            storedFields[field] = new(source, ProfileSelection.Version(value), "stored-value", row?.FetchedAtUtc,
                row == null ? null : row.FetchState != CatalogFetchState.Fetched || row.RefreshAfterUtc == null ||
                    row.RefreshAfterUtc <= DateTime.UtcNow);
        }
        Stored("profile", fallback.Profile, "legacy-label");
        Stored("country", fallback.Country, "legacy-label");
        fallback = fallback with { DiscogsId = id, Selection = storedFields };
        if (kind == "label")
        {
            var nameKey = CatalogKeys.NameKey(name);
            var labels = db.CatalogLabels.AsNoTracking();
            var local = id.HasValue
                ? await labels.SingleOrDefaultAsync(l => l.DiscogsId == id, ct)
                : await UniqueLabelAsync();
            async Task<CatalogLabel?> UniqueLabelAsync()
            {
                var matches = await labels.Where(l => l.NameKey == nameKey).Take(2).ToListAsync(ct);
                return matches.Count == 1 && string.Equals(matches[0].Name, name, StringComparison.OrdinalIgnoreCase)
                    ? matches[0] : null;
            }
            if (local != null)
            {
                id = local.DiscogsId;
                Stored("profile", local.Profile, "discogs", local);
                fallback = fallback with { DiscogsId = id, CatalogId = local.Id, Profile = local.Profile ?? fallback.Profile,
                    DiscogsUrl = $"https://www.discogs.com/label/{id}" };
            }
        }
        else
        {
            var localId = await catalog.FindArtistForLibraryNameAsync(name, ct);
            if (localId.HasValue && await db.CatalogArtists.AsNoTracking().SingleOrDefaultAsync(a => a.Id == localId, ct) is {} local)
            {
                id = local.DiscogsId;
                Stored("profile", local.Profile, "discogs", local);
                Stored("realName", local.RealName, "discogs", local);
                fallback = fallback with { DiscogsId = id, CatalogId = local.Id, Profile = local.Profile, RealName = local.RealName,
                    DiscogsUrl = $"https://www.discogs.com/artist/{id}" };
            }
        }
        try
        {
            if (id == null && kind == "label")
            {
                var result = await discogs.SearchAsync(new(Type: kind, Query: name), perPage: 100, ct: ct);
                id = UniqueExactId(result, kind, name);
            }
            if (id == null) return stored is null ? Results.NoContent() : Results.Ok(fallback);
            fallback = fallback with { DiscogsId = id };
            var snapshot = await db.CatalogRawSnapshots.AsNoTracking()
                .Where(s => s.ResourceKind == kind && s.DiscogsId == id)
                .OrderByDescending(s => s.FetchedAtUtc).ThenByDescending(s => s.Id).FirstOrDefaultAsync(ct);
            string version;
            if (kind == "label")
            {
                DiscogsLabel? label;
                if (snapshot == null)
                {
                    var document = await discogs.GetLabelAsync(id.Value, ct);
                    if (document == null) return Results.Ok(fallback);
                    await ingestor.UpsertLabelAsync(document, ct);
                    version = ProfileSelection.Version(document.RawJson);
                    label = document.Value;
                }
                else
                {
                    version = snapshot.PayloadHash;
                    label = JsonSerializer.Deserialize<DiscogsLabel>(snapshot.PayloadJson, DiscogsJson.Options);
                }
                if (label == null) return Results.Ok(fallback);
                var country = fallback.Country ?? CountryFromProfile(label.Profile);
                var selected = new Dictionary<string, ProfileEvidence>();
                if (fallback.Country != null)
                    selected["country"] = new("legacy-label", ProfileSelection.Version(fallback.Country), "stored-value");
                if (label.Profile == null && fallback.Profile != null)
                    selected["profile"] = fallback.Selection?.GetValueOrDefault("profile")
                        ?? new("legacy-label", ProfileSelection.Version(fallback.Profile), "stored-value");
                if (string.IsNullOrWhiteSpace(country))
                {
                    var observation = await MusicBrainzObservation<string>.ReadAsync($"discogs-label-country-{id}",
                        () => musicBrainz.CountryForDiscogsLabelAsync(id.Value, ct), cache, ct);
                    if (observation != null)
                    {
                        country = observation.Value;
                        selected["country"] = observation.Evidence with { Reason = "confirmed-label-relation" };
                    }
                }
                return Results.Ok(await WithCatalogImagesAsync(fallback with {
                    Selection = selected,
                    DiscogsId = id, Country = country,
                    Profile = label.Profile ?? fallback.Profile,
                    Image = Portrait(label.Images),
                    Parent = label.ParentLabel is { Id: > 0, Name: {} parent } p
                        ? new(parent, $"https://www.discogs.com/label/{p.Id}") : null,
                    Sublabels = (label.Sublabels ?? []).Where(l => l.Id > 0 && !string.IsNullOrWhiteSpace(l.Name))
                        .DistinctBy(l => l.Id).Select(l => new ProfileLink(l.Name!, $"https://www.discogs.com/label/{l.Id}")).ToArray(),
                    Links = (label.Urls ?? []).Select(Web).OfType<string>().Distinct().ToArray(),
                    DiscogsUrl = $"https://www.discogs.com/label/{id}"
                }, CatalogEntityKind.Label, version, db, ct));
            }
            DiscogsArtist? artist;
            if (snapshot == null)
            {
                var document = await discogs.GetArtistAsync(id.Value, ct);
                if (document == null) return Results.Ok(fallback);
                await ingestor.UpsertArtistAsync(document, ct);
                artist = document.Value;
                version = ProfileSelection.Version(document.RawJson);
            }
            else
            {
                artist = JsonSerializer.Deserialize<DiscogsArtist>(snapshot.PayloadJson, DiscogsJson.Options);
                version = snapshot.PayloadHash;
            }
            return artist == null ? Results.NoContent() : Results.Ok(await WithCatalogImagesAsync(fallback with {
                Selection = null, Profile = artist.Profile, Image = Portrait(artist.Images), RealName = artist.Realname,
                Aliases = Artists(artist.Aliases), Groups = Artists(artist.Groups), Members = Artists(artist.Members), Variations = artist.Namevariations ?? [],
                Links = (artist.Urls ?? []).Select(Web).OfType<string>().Distinct().ToArray(),
                DiscogsUrl = $"https://www.discogs.com/artist/{id}"
            }, CatalogEntityKind.Artist, version, db, ct));
        }
        catch (Exception ex) when (ex is DiscogsApiException or ProviderRateLimitedException or HttpRequestException)
        {
            return stored != null || fallback.DiscogsId != null ? Results.Ok(fallback) : Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
        }
    }
}
