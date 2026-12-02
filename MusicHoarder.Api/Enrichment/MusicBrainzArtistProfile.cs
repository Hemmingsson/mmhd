using System.Text.Json.Nodes;

namespace MusicHoarder.Api.Enrichment;

public sealed record MusicBrainzArtistRelation(string Name, string Url, bool IsMember);
public sealed record MusicBrainzArtistProfile(string Url, string? Description, string? Country,
    IReadOnlyList<string> Aliases, IReadOnlyList<string> Links, IReadOnlyList<MusicBrainzArtistRelation> Relationships);

public sealed partial class MusicBrainzWebService
{
    // Resolve a provider identity through an explicit relationship, never a same-name search.
    public async Task<MusicBrainzArtistProfile?> ArtistProfileForUrlAsync(string url, CancellationToken ct)
    {
        var entry = await GetAsync<JsonObject>($"url?resource={Uri.EscapeDataString(url)}&inc=artist-rels&fmt=json", ct, preserveTransientFailure: true);
        var ids = (entry?["relations"] as JsonArray ?? [])
            .Select(r => (string?)r?["artist"]?["id"]).OfType<string>().Distinct().ToArray();
        if (ids.Length != 1 || !Guid.TryParse(ids[0], out var id)) return null;
        var artist = await GetAsync<JsonObject>($"artist/{id:D}?inc=aliases+artist-rels+url-rels+annotation&fmt=json", ct, preserveTransientFailure: true);
        return artist is null ? null : MapArtistProfile(id, artist);
    }

    internal static MusicBrainzArtistProfile MapArtistProfile(Guid id, JsonObject artist)
    {
        var relations = artist["relations"] as JsonArray ?? [];
        var members = relations.Where(r => (string?)r?["type"] == "member of band")
            .Where(r => Guid.TryParse((string?)r?["artist"]?["id"], out _) && !string.IsNullOrWhiteSpace((string?)r?["artist"]?["name"]))
            .Select(r => new MusicBrainzArtistRelation((string)r!["artist"]!["name"]!,
                $"https://musicbrainz.org/artist/{(string)r["artist"]!["id"]!}", (string?)r["direction"] == "backward")).ToArray();
        return new($"https://musicbrainz.org/artist/{id:D}", (string?)artist["annotation"], (string?)artist["country"],
            (artist["aliases"] as JsonArray ?? []).Select(a => (string?)a?["name"]).OfType<string>().Distinct().ToArray(),
            relations.Select(r => (string?)r?["url"]?["resource"]).OfType<string>().Distinct().ToArray(), members);
    }
}
