import type { CatalogReleaseDetailDto } from './types.ts';

type Classification = NonNullable<CatalogReleaseDetailDto['classifications']>[number];

/** In-app browse target for a reconciled genre/style term (never the library `/genres` browser). */
export function classificationBrowseHref(term: Classification): string | null {
  const name = (term.canonical ?? term.original).trim();
  if (!name) return null;
  if (term.kind === 'genre' && term.genreId != null) {
    return `/catalog?tab=styles&q=${encodeURIComponent(name)}`;
  }
  return `/catalog?tab=releases&style=${encodeURIComponent(name)}`;
}

export function catalogArtistHref(id: number): string {
  return `/catalog/artists/${id}`;
}

export function catalogLabelHref(id: number): string {
  return `/catalog/labels/${id}`;
}

export function catalogReleaseHref(id: number): string {
  return `/catalog/releases/${id}`;
}

export function catalogMasterHref(id: number): string {
  return `/catalog/masters/${id}`;
}