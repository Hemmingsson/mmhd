namespace MusicHoarder.Api.Catalog;

/// <summary>
/// Stable identity for one line in an artist or label discography list. Matches the persisted
/// <c>CatalogDiscographyEntries</c> unique key (item kind + Discogs id + role), so re-renders after
/// refresh keep the same keys even when several roles point at one master row id.
/// </summary>
public static class CatalogDiscographyListKeys
{
    public static string Format(string kind, long discogsId, string? role) =>
        $"{kind}:{discogsId}:{role?.Trim() ?? ""}";
}
