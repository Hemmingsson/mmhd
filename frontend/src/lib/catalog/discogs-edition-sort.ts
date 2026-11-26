import type { CatalogDiscographyItemDto } from './types.ts';

/** Sort paginated Discogs edition merges in DiscogsEditions when the viewer picks newest/oldest/title. */
export function compareDiscogsEditions(
  a: CatalogDiscographyItemDto,
  b: CatalogDiscographyItemDto,
  sort: string
): number {
  const ownedDelta = Number(b.owned) - Number(a.owned);
  if (ownedDelta) return ownedDelta;
  if (sort !== 'title') {
    if (!a.year && b.year) return 1;
    if (a.year && !b.year) return -1;
    const delta = (b.year ?? 0) - (a.year ?? 0);
    if (delta) return sort === 'newest' ? delta : -delta;
  }
  return (a.title ?? '').localeCompare(b.title ?? '') || a.discogsId - b.discogsId;
}
