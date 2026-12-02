using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using MusicHoarder.Api.Persistence;

namespace MusicHoarder.Api.Catalog.Query;

internal static class EditionClassifications
{
    internal static async Task<CatalogReleaseDetailDto> ReadAsync(MusicHoarderDbContext db, CatalogRelease release,
        CatalogReleaseDetailDto detail, CancellationToken ct)
    {
        var styles = release.SourceStyles ?? detail.Styles;
        // Rollback writers refresh snapshots and normalized joins, but leave SourceStyles alone.
        // Check the snapshot even when joins match: normalization discards unknown styles.
        var payload = await db.CatalogRawSnapshots.AsNoTracking()
            .Where(s => s.ResourceKind == "release" && s.DiscogsId == release.DiscogsId)
            .OrderByDescending(s => s.FetchedAtUtc).ThenByDescending(s => s.Id)
            .Select(s => s.PayloadJson).FirstOrDefaultAsync(ct);
        if (payload is not null)
        {
            try
            {
                using var snapshot = JsonDocument.Parse(payload);
                // A release snapshot from an old writer is a JSON object. Missing or null styles
                // means no styles after that refresh — do not keep stale SourceStyles.
                if (snapshot.RootElement.ValueKind == JsonValueKind.Object &&
                    snapshot.RootElement.TryGetProperty("id", out _))
                {
                    IReadOnlyList<string> latest = [];
                    if (snapshot.RootElement.TryGetProperty("styles", out var raw))
                    {
                        if (raw.ValueKind == JsonValueKind.Array)
                            latest = CatalogDtoMapper.ParseDescriptions(raw.GetRawText());
                        else if (raw.ValueKind != JsonValueKind.Null)
                            latest = styles; // Unexpected shape: keep stored fallback.
                    }
                    if (!styles.SequenceEqual(latest)) styles = latest;
                }
            }
            catch (JsonException) { /* Unrecoverable snapshots keep the stored style fallback. */ }
        }
        var genres = CatalogDtoMapper.ParseDescriptions(release.GenresJson);
        var mapped = await db.Set<CatalogEditionGenre>().AsNoTracking().Where(g => g.ReleaseId == release.Id)
            .OrderBy(g => g.Sequence).ToListAsync(ct);
        // An older writer can refresh the JSON without replacing the joins during rollback.
        var mappedGenres = genres.SequenceEqual(mapped.Select(g => g.Original))
            ? mapped.Select(g => Metadata.DiscogsGenres.Classify(g.Original, "Discogs", "genres") with { GenreId = g.GenreId })
            : genres.Select(g => Metadata.DiscogsGenres.Classify(g, "Discogs", "genres"));
        var classifications = mappedGenres
            .Concat(styles.Select(s => Metadata.DiscogsGenres.Classify(s, "Discogs", "styles")))
            .ToList();
        var local = await db.Songs.AsNoTracking()
            .Where(s => s.DiscogsReleaseId == release.DiscogsId && s.DeletedAtUtc == null)
            .Select(s => new { s.Genre, s.Tags, s.Title, s.Artist, s.Isrc, s.MusicBrainzId, s.SpotifyId, s.ProviderAttempts }).ToListAsync(ct);
        var libraryTerms = local.SelectMany(s =>
            Terms(s.Genre).Select(g => Metadata.DiscogsGenres.Classify(g, "Library", "genre"))
                .Concat(s.Tags.Select(t => Metadata.DiscogsGenres.Classify(t, "Library", "tags")))).ToHashSet();
        foreach (var song in local)
        {
            foreach (var attempt in song.ProviderAttempts)
            {
                var evidence = Metadata.ProviderTags.MatchedRecording(attempt, song.Artist, song.Title, song.Isrc,
                    song.MusicBrainzId, song.SpotifyId);
                if (evidence is null) continue;
                var source = attempt.Provider.ToString();
                libraryTerms.UnionWith(Terms(evidence.Genre).Select(g => Metadata.DiscogsGenres.Classify(g, source, "genre")));
                libraryTerms.UnionWith((evidence.Tags ?? []).Select(t => Metadata.DiscogsGenres.Classify(t, source, "tags")));
            }
        }
        var personalTags = await db.EditionPersonalTags.Where(t => t.ReleaseId == release.Id)
            .OrderBy(t => t.Term).Select(t => t.Term).ToListAsync(ct);

        var sortedLibraryTerms = libraryTerms.OrderBy(t => t.Source, StringComparer.Ordinal)
            .ThenBy(t => t.Field, StringComparer.Ordinal).ThenBy(t => t.Original, StringComparer.Ordinal);
        return detail with
        {
            Classifications = classifications.Concat(sortedLibraryTerms).ToArray(),
            PersonalTags = personalTags
        };
    }

    private static string[] Terms(string? value) =>
        value?.Split([';', '|', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries) ?? [];
}
