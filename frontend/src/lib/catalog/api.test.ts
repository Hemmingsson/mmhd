import { describe, expect, it, vi, beforeEach, afterEach } from 'vitest';
import {
  catalogImageSrc,
  fetchJointArtistSection,
  parseDiscogsRef,
  queueSpotifyAlbum,
  resolveDiscogsArtist,
  resolveDiscogsLabel,
  resolveDiscogsMaster,
  resolveDiscogsRelease
} from './api.ts';
import type { CatalogImageDto } from './types.ts';

describe('parseDiscogsRef', () => {
  it('parses Discogs URLs', () => {
    expect(parseDiscogsRef('https://www.discogs.com/release/12345-Some-Title')).toEqual({
      kind: 'Release',
      discogsId: 12345
    });
    expect(parseDiscogsRef('https://www.discogs.com/artist/99')).toEqual({
      kind: 'Artist',
      discogsId: 99
    });
    expect(parseDiscogsRef('https://www.discogs.com/master/7')).toEqual({
      kind: 'Master',
      discogsId: 7
    });
    expect(parseDiscogsRef('https://www.discogs.com/label/3')).toEqual({
      kind: 'Label',
      discogsId: 3
    });
  });

  it('parses a bare id with a fallback kind', () => {
    expect(parseDiscogsRef('4242')).toEqual({ kind: 'Release', discogsId: 4242 });
    expect(parseDiscogsRef('4242', 'Artist')).toEqual({ kind: 'Artist', discogsId: 4242 });
  });

  it('parses kind-prefixed ids', () => {
    expect(parseDiscogsRef('artist/55')).toEqual({ kind: 'Artist', discogsId: 55 });
    expect(parseDiscogsRef('release: 9')).toEqual({ kind: 'Release', discogsId: 9 });
  });

  it('returns null for junk', () => {
    expect(parseDiscogsRef('')).toBeNull();
    expect(parseDiscogsRef('not a ref')).toBeNull();
  });
});

describe('resolveDiscogs open helpers', () => {
  beforeEach(() => {
    vi.stubGlobal(
      'fetch',
      vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
        const url = String(input);
        const method = init?.method ?? 'GET';
        if (method === 'POST' && url.endsWith('/api/catalog/discogs/releases/42/resolve')) {
          return new Response(JSON.stringify({ id: 7 }), { status: 200 });
        }
        if (method === 'POST' && url.endsWith('/api/catalog/discogs/masters/565/resolve')) {
          return new Response(JSON.stringify({ id: 12 }), { status: 200 });
        }
        if (method === 'POST' && url.endsWith('/api/catalog/discogs/artists/45/resolve')) {
          return new Response(JSON.stringify({ id: 17 }), { status: 200 });
        }
        if (method === 'POST' && url.endsWith('/api/catalog/discogs/labels/827/resolve')) {
          return new Response(JSON.stringify({ id: 31 }), { status: 200 });
        }
        return new Response('', { status: 404 });
      })
    );
  });

  afterEach(() => {
    vi.unstubAllGlobals();
  });

  it('resolveDiscogsRelease posts to the catalog ensure endpoint', async () => {
    await expect(resolveDiscogsRelease(42)).resolves.toEqual({ id: 7 });
    expect(fetch).toHaveBeenCalledWith(
      '/api/mh/api/catalog/discogs/releases/42/resolve',
      expect.objectContaining({ method: 'POST' })
    );
  });

  it('resolveDiscogsMaster posts to the catalog ensure endpoint', async () => {
    await expect(resolveDiscogsMaster(565)).resolves.toEqual({ id: 12 });
    expect(fetch).toHaveBeenCalledWith(
      '/api/mh/api/catalog/discogs/masters/565/resolve',
      expect.objectContaining({ method: 'POST' })
    );
  });

  it('resolveDiscogsArtist posts to the catalog ensure endpoint', async () => {
    await expect(resolveDiscogsArtist(45)).resolves.toEqual({ id: 17 });
    expect(fetch).toHaveBeenCalledWith(
      '/api/mh/api/catalog/discogs/artists/45/resolve',
      expect.objectContaining({ method: 'POST' })
    );
  });

  it('resolveDiscogsLabel posts to the catalog ensure endpoint', async () => {
    await expect(resolveDiscogsLabel(827)).resolves.toEqual({ id: 31 });
    expect(fetch).toHaveBeenCalledWith(
      '/api/mh/api/catalog/discogs/labels/827/resolve',
      expect.objectContaining({ method: 'POST' })
    );
  });
});

describe('catalogImageSrc', () => {
  it('uses the local catalog image route when local', () => {
    const image: CatalogImageDto = {
      id: 12,
      type: 'primary',
      url: 'https://i.discogs.com/x.jpg',
      thumbnailUrl: 'https://i.discogs.com/t.jpg',
      width: 600,
      height: 600,
      local: true
    };
    expect(catalogImageSrc(image)).toBe('/api/mh/api/catalog/images/12');
  });

  it('uses remote URLs when not local', () => {
    const image: CatalogImageDto = {
      id: 1,
      type: 'primary',
      url: 'https://i.discogs.com/x.jpg',
      thumbnailUrl: 'https://i.discogs.com/t.jpg',
      width: null,
      height: null,
      local: false
    };
    expect(catalogImageSrc(image, true)).toBe('https://i.discogs.com/t.jpg');
    expect(catalogImageSrc(image)).toBe('https://i.discogs.com/x.jpg');
  });
});

describe('joint artist API helpers', () => {
  afterEach(() => {
    vi.unstubAllGlobals();
  });

  it('fetchJointArtistSection requests the single-source endpoint with query params', async () => {
    vi.stubGlobal(
      'fetch',
      vi.fn(
        async () =>
          new Response(
            JSON.stringify({
              source: 'spotify',
              status: 'ok',
              matchedName: 'Daft Punk',
              matchedId: null,
              releases: [],
              message: null
            }),
            { status: 200 }
          )
      )
    );

    const section = await fetchJointArtistSection('spotify', 'Daft Punk');
    expect(section.status).toBe('ok');
    expect(fetch).toHaveBeenCalledWith(
      '/api/mh/api/catalog/joint/artist?source=spotify&name=Daft+Punk',
      expect.any(Object)
    );

    await fetchJointArtistSection('deezer', 'X', 42);
    expect(fetch).toHaveBeenCalledWith(
      '/api/mh/api/catalog/joint/artist?source=deezer&name=X&artistId=42',
      expect.any(Object)
    );
  });

  it('queueSpotifyAlbum posts artist, albumIds, and kind in-app', async () => {
    vi.stubGlobal(
      'fetch',
      vi.fn(
        async () =>
          new Response(
            JSON.stringify({
              queued: 2,
              capped: 0,
              alreadyOwned: 0,
              alreadyQueued: 0,
              jobStarted: true,
              title: 'Discovery',
              error: null
            }),
            { status: 200 }
          )
      )
    );

    const res = await queueSpotifyAlbum('Daft Punk', ['s1'], 'album');
    expect(res.queued).toBe(2);
    expect(fetch).toHaveBeenCalledWith(
      '/api/mh/api/catalog/joint/spotify/queue',
      expect.objectContaining({
        method: 'POST',
        body: JSON.stringify({ artist: 'Daft Punk', albumIds: ['s1'], kind: 'album' })
      })
    );
  });
});
