import type { CatalogImageDto } from '#lib/catalog/types.ts';
import { discogsBracketEntityHref } from '#lib/catalog/links.ts';
import { API_PREFIX } from '#lib/library-requests.ts';

export interface ProfileLink {
  name: string;
  url: string;
}
export interface LibraryProfile {
  name: string;
  profile: string | null;
  country: string | null;
  realName: string | null;
  image: string | null;
  parent: ProfileLink | null;
  aliases: ProfileLink[];
  groups: ProfileLink[];
  variations: string[];
  links: string[];
  catalogId?: number | null;
  images?: CatalogImageDto[];
  members?: ProfileLink[];
  sublabels?: ProfileLink[];
  discogsId: number | null;
  discogsUrl: string | null;
}

export async function fetchLibraryProfile(
  kind: 'artist' | 'label',
  name: string,
  signal?: AbortSignal
) {
  const query = new URLSearchParams({ kind, name });
  const result = await fetch(`${API_PREFIX}/api/catalog/library-profile?${query}`, { signal });
  if (!result.ok) throw new Error('Profile lookup failed');
  if (result.status === 204) return null;
  return (await result.json()) as LibraryProfile;
}

export function countryName(value: string): string {
  return /^[a-z]{2}$/i.test(value)
    ? (new Intl.DisplayNames(['en'], { type: 'region' }).of(value.toUpperCase()) ?? value)
    : value;
}

// Discogs profiles contain bracketed cross-references. Render text and links without injecting HTML.
export function profileParts(text: string) {
  const parts: { text: string; href?: string }[] = [];
  let offset = 0;
  const value = text.replace(/\[\/?(?:b|i|u)\]/gi, '');
  for (const match of value.matchAll(/\[([alrm])(?:(\d+)|=([^\]]+))\]/gi)) {
    parts.push({ text: value.slice(offset, match.index) });
    const bracket = match[1].toLowerCase() as 'a' | 'l' | 'r' | 'm';
    const entity = { a: 'artist', l: 'label', r: 'release', m: 'master' }[bracket];
    const name = match[3] ?? `${entity} ${match[2]}`;
    const href = discogsBracketEntityHref(bracket, match[2], match[3]);
    parts.push({
      text: name,
      ...(href ? { href } : {})
    });
    offset = match.index + match[0].length;
  }
  parts.push({ text: value.slice(offset) });
  return parts;
}
