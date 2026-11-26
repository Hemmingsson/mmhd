import type { CatalogDiscographyItemDto } from './types.ts';
import { catalogMasterHref, catalogReleaseHref } from './links.ts';
import { listenReleaseHref } from './listen-release-navigation.ts';

type BrowseOptions = { context?: 'catalog' | 'listen'; returnTo?: string | null };

/** In-app browse target for a Discogs edition row — never discogs.com. */
export function discogsDiscographyItemHref(
  item: CatalogDiscographyItemDto,
  options: BrowseOptions = {}
): string {
  if (options.context === 'listen') {
    if (item.kind === 'release') {
      return listenReleaseHref(
        { releaseId: item.releaseId, discogsId: item.discogsId },
        options.returnTo
      );
    }
    if (item.kind === 'master' && item.editionDiscogsId != null) {
      return listenReleaseHref(
        { releaseId: null, discogsId: item.editionDiscogsId },
        options.returnTo
      );
    }
  }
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
