export type ListenReleaseBackTarget = { label: string; href: string };

type ReleaseIdentity = { releaseId: number | null; discogsId: number };

const LISTEN_ORIGIN = 'https://listen.invalid';
const DEFAULT_BACK: ListenReleaseBackTarget = { label: 'Albums', href: '/library' };

/** In-app Listen detail URL, retaining the Discogs identity and the originating Listen page. */
export function listenReleaseHref(identity: ReleaseIdentity, from?: string | null): string {
  const path =
    identity.releaseId != null && identity.releaseId > 0
      ? `/library/releases/${identity.releaseId}`
      : `/library/releases/discogs/${identity.discogsId}`;
  const query = new URLSearchParams({ source: 'discogs', sourceId: String(identity.discogsId) });
  if (from && from.startsWith('/') && !from.startsWith('//')) query.set('from', from);
  return `${path}?${query}`;
}

/** Validated Back target for a pushed Listen release detail. */
export function listenReleaseBackTarget(from: string | null): ListenReleaseBackTarget {
  if (!from || !from.startsWith('/') || from.startsWith('//')) return DEFAULT_BACK;
  try {
    const url = new URL(from, LISTEN_ORIGIN);
    if (url.origin !== LISTEN_ORIGIN) return DEFAULT_BACK;
    const href = `${url.pathname}${url.search}${url.hash}`;

    if (url.pathname === '/labels') {
      const name = url.searchParams.get('name')?.trim();
      return name ? { label: name, href } : { label: 'Labels', href: '/labels' };
    }
    if (url.pathname === '/library') {
      const artist = url.searchParams.get('artist')?.trim();
      return artist ? { label: artist, href } : DEFAULT_BACK;
    }
    if (url.pathname === '/artists') return { label: 'Artists', href };
  } catch {
    return DEFAULT_BACK;
  }
  return DEFAULT_BACK;
}
