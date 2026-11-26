import type { ProfileLink } from '#lib/library/library-profile.ts';
import { parseDiscogsRef } from './api.ts';
import type { CatalogReleaseDetailDto } from './types.ts';

export type CatalogGraphEntityKind = 'artist' | 'label' | 'release' | 'master';

type CatalogGraphRef = {
  id?: number | null;
  discogsId?: number | null;
};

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

/** Resolved library profile row (Listen) — catalog id first, else in-app Discogs open. */
export function libraryProfileCatalogHref(
  kind: 'artist' | 'label',
  profile: { catalogId?: number | null; discogsId?: number | null }
): string | null {
  if (profile.catalogId != null && profile.catalogId > 0) {
    return kind === 'artist'
      ? catalogArtistHref(profile.catalogId)
      : catalogLabelHref(profile.catalogId);
  }
  const discogsId = profile.discogsId;
  if (discogsId != null && discogsId > 0) {
    return catalogDiscogsEntityHref(kind, discogsId);
  }
  return null;
}

/** In-app open path that Ensures a Discogs row when the catalog graph has no local id yet. */
export function catalogDiscogsEntityHref(kind: CatalogGraphEntityKind, discogsId: number): string {
  return `/catalog/discogs/${kind}s/${discogsId}`;
}

/** Catalog edge: prefer a reconciled row, else the in-app Discogs open route. */
export function catalogRefHref(entity: 'artist' | 'label', ref: CatalogGraphRef): string | null {
  if (ref.id != null && ref.id > 0) {
    return entity === 'artist' ? catalogArtistHref(ref.id) : catalogLabelHref(ref.id);
  }
  const discogsId = ref.discogsId;
  if (discogsId != null && discogsId > 0) {
    return catalogDiscogsEntityHref(entity, discogsId);
  }
  return null;
}

export function parseDiscogsProfileUrl(url: string): {
  kind: CatalogGraphEntityKind;
  discogsId: number;
} | null {
  const parsed = parseDiscogsRef(url);
  if (!parsed) return null;
  const kindMap = {
    Artist: 'artist',
    Label: 'label',
    Release: 'release',
    Master: 'master'
  } as const satisfies Record<string, CatalogGraphEntityKind>;
  return { kind: kindMap[parsed.kind], discogsId: parsed.discogsId };
}

export function profileLinkInAppHref(
  link: ProfileLink,
  opts?: { catalogId?: number | null; entity?: 'artist' | 'label' }
): string | null {
  if (opts?.catalogId != null && opts.catalogId > 0 && opts.entity) {
    return opts.entity === 'artist'
      ? catalogArtistHref(opts.catalogId)
      : catalogLabelHref(opts.catalogId);
  }
  const parsed = parseDiscogsProfileUrl(link.url);
  if (!parsed) return null;
  return catalogDiscogsEntityHref(parsed.kind, parsed.discogsId);
}

export function discogsBracketEntityHref(
  type: 'a' | 'l' | 'r' | 'm',
  discogsId?: string,
  name?: string
): string | null {
  const id = discogsId ? Number(discogsId) : NaN;
  const kindMap = { a: 'artist', l: 'label', r: 'release', m: 'master' } as const;
  const kind = kindMap[type];
  if (Number.isFinite(id) && id > 0) {
    return catalogDiscogsEntityHref(kind, id);
  }
  const label = name?.trim();
  if (!label) return null;
  const tab = type === 'a' ? 'artists' : type === 'l' ? 'labels' : 'releases';
  return `/catalog?tab=${tab}&q=${encodeURIComponent(label)}`;
}
