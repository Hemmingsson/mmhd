import type { CatalogDiscographyItemDto } from './types.ts';
import { catalogMasterHref, catalogReleaseHref } from './links.ts';

/** In-app browse target for a Discogs edition row — never discogs.com. */
export function discogsDiscographyItemHref(item: CatalogDiscographyItemDto): string {
  if (item.kind === 'master' && item.masterId != null) {
    return catalogMasterHref(item.masterId);
  }
  if (item.releaseId != null) {
    return catalogReleaseHref(item.releaseId);
  }
  if (item.kind === 'master') {
    return `/catalog/discogs/masters/${item.discogsId}`;
  }
  const discogsId = item.editionDiscogsId ?? item.discogsId;
  return `/catalog/discogs/releases/${discogsId}`;
}
