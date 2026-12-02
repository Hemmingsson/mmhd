import type { CatalogDiscographyItemDto } from '#lib/catalog/types.ts';

/** Matches MusicHoarder.Api.Catalog.CatalogDiscographyListKeys.Format. */
export function catalogDiscographyListKey(item: CatalogDiscographyItemDto): string {
  if (item.listKey) return item.listKey;
  const role = item.role?.trim() ?? '';
  return `${item.kind}:${item.discogsId}:${role}`;
}

/** Every key in a discography list must be unique or Svelte throws each_key_duplicate. */
export function assertUniqueDiscographyListKeys(items: readonly CatalogDiscographyItemDto[]): void {
  const seen = new Set<string>();
  for (const item of items) {
    const key = catalogDiscographyListKey(item);
    if (seen.has(key)) {
      throw new Error(`duplicate discography list key: ${key}`);
    }
    seen.add(key);
  }
}
