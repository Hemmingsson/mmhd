using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using MusicHoarder.Api.Enrichment;
using MusicHoarder.Api.Persistence;

namespace MusicHoarder.Api.Catalog.Selection;

internal sealed record ProfileEvidence(string Source, string EvidenceVersion, string Reason, DateTime? FetchedAtUtc = null,
    bool? Stale = null, ProfileEvidence? Underlying = null, IReadOnlyList<ProfileEvidence>? Contributors = null,
    string VersionKind = "mapped-content-sha256");

internal sealed record ProfileCandidate(string Field, string Value, ProfileEvidence Evidence);

internal static class ProfileSelection
{
    internal static string Version(string payload) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(payload)));

    internal static IEnumerable<ProfileCandidate> Discogs(LibraryProfile profile)
    {
        foreach (var (field, value) in new[] { ("profile", profile.Profile), ("image", profile.Image),
            ("realName", profile.RealName), ("country", profile.Country) })
            if (!string.IsNullOrWhiteSpace(value))
                yield return new(field, value, profile.Selection?.GetValueOrDefault(field)
                    ?? new("discogs", Version(value), "only-source"));
    }

    internal static IEnumerable<ProfileCandidate> Deezer(ArtistCatalogLink? link, string? image)
    {
        if (link != null && image != null)
            yield return new("image", image, new("deezer", Version(JsonSerializer.Serialize(new { link.DeezerArtistId, image })),
                "only-source", link.CheckedAtUtc == default ? null : link.CheckedAtUtc));
    }

    internal static IEnumerable<ProfileCandidate> MusicBrainz(MusicBrainzObservation<MusicBrainzArtistProfile> observation)
    {
        var (profile, evidence) = observation;
        if (!string.IsNullOrWhiteSpace(profile.Description)) yield return new("profile", profile.Description, evidence);
        if (!string.IsNullOrWhiteSpace(profile.Country)) yield return new("country", profile.Country, evidence);
    }

    internal static LibraryProfile Contribute(LibraryProfile profile, string field, ProfileEvidence additional)
    {
        var fields = profile.Selection?.ToDictionary() ?? new Dictionary<string, ProfileEvidence>();
        if (fields.TryGetValue(field, out var existing))
        {
            var sources = (existing.Contributors ?? [existing]).Append(additional).ToArray();
            fields[field] = new("multiple", Version(JsonSerializer.Serialize(sources.Select(s => s.EvidenceVersion))),
                "union", Stale: sources.Any(s => s.Stale == true), Contributors: sources);
        }
        else fields[field] = additional;
        return profile with { Selection = fields };
    }

    internal static LibraryProfile Apply(LibraryProfile profile, IEnumerable<ProfileCandidate> observations,
        IConfigurationSection? preferences = null)
    {
        var selection = profile.Selection?.ToDictionary() ?? new Dictionary<string, ProfileEvidence>();
        foreach (var group in observations.GroupBy(c => c.Field))
        {
            var preferred = group.Key == "country" ? "musicbrainz" : "discogs";
            var winner = group.OrderByDescending(c => c.Evidence.Source == "owner")
                .ThenByDescending(c => string.Equals(c.Evidence.Source, preferences?[group.Key], StringComparison.OrdinalIgnoreCase))
                .ThenByDescending(c => c.Evidence.Source == preferred).First();
            var reason = winner.Evidence.Source == "owner" ? "manual-lock" :
                group.Skip(1).Any() ? "field-preference" : winner.Evidence.Reason;
            selection[group.Key] = winner.Evidence with { Reason = reason };
            profile = group.Key switch
            {
                "profile" => profile with { Profile = winner.Value },
                "country" => profile with { Country = winner.Value },
                "image" => profile with { Image = winner.Value },
                "realName" => profile with { RealName = winner.Value },
                _ => throw new ArgumentOutOfRangeException(nameof(observations))
            };
        }
        return profile with { Selection = selection };
    }
}
