import { flushSync, mount, unmount } from 'svelte';
import { describe, expect, it, vi } from 'vitest';
import type { AlbumSummary } from '#lib/api-client.ts';
import { groupByLabel, recordLabels } from '#lib/library/labels.ts';
import { SvelteMap } from 'svelte/reactivity';
import LabelPage from './LabelPage.svelte';
import LabelPageHarness from './LabelPageHarness.svelte';
import {
  createLabelPortraitLoader,
  type LabelPortraitFetch,
  type LabelPortraitPage
} from '#lib/library/label-portraits.ts';

vi.mock('$app/state', () => ({
  page: {
    url: new URL('http://localhost/labels'),
    data: { user: { role: 'Admin', isAdmin: true } }
  }
}));

function labels(count: number) {
  return Array.from({ length: count }, (_, index) => ({
    name: `Label ${String(index).padStart(5, '0')}`,
    albums: []
  }));
}

function detailGroups(albumCount: number, songsPerAlbum: number) {
  let id = 1;
  const albums = Array.from({ length: albumCount }, (_, albumIndex) => ({
    key: `synthetic-album-${albumIndex}`,
    title: `Synthetic record ${String(albumIndex).padStart(4, '0')}`,
    artist: `Synthetic artist ${albumIndex}`,
    year: 2000 + (albumIndex % 25),
    releaseDate: `20${String(albumIndex % 25).padStart(2, '0')}-01-01`,
    label: 'Synthetic detail label',
    coverUrl: null,
    songs: Array.from({ length: songsPerAlbum }, (_, songIndex) => {
      const currentId = id++;
      return {
        id: currentId,
        title: `Synthetic track ${currentId}`,
        artist: `Synthetic artist ${Math.floor((currentId - 1) / songsPerAlbum)}`,
        artists: `Synthetic artist ${Math.floor((currentId - 1) / songsPerAlbum)}`,
        label: 'Synthetic detail label',
        trackNumber: songIndex + 1,
        durationSeconds: 180
      };
    })
  }));
  return [{ name: 'Synthetic detail label', albums }];
}

function scrollHost() {
  const viewport = document.createElement('div');
  viewport.dataset.scrollAreaViewport = '';
  viewport.style.overflowY = 'auto';
  Object.defineProperties(viewport, {
    clientHeight: { configurable: true, value: 640 },
    clientWidth: { configurable: true, value: 1200 }
  });
  viewport.getBoundingClientRect = () => new DOMRect(0, 0, 1200, 640);
  document.body.append(viewport);
  return viewport;
}

async function settle() {
  flushSync();
  await new Promise((resolve) => setTimeout(resolve, 20));
  flushSync();
}

function profile(name: string, bio: string) {
  return {
    name,
    profile: bio,
    country: null,
    realName: null,
    image: null,
    parent: null,
    aliases: [],
    groups: [],
    variations: [],
    links: [],
    catalogId: null,
    discogsId: null,
    discogsUrl: null,
    sublabels: []
  };
}

describe('mounted Labels page', () => {
  it('mounts a synthetic 5,000-track label detail with bounded list windows', async () => {
    vi.stubGlobal(
      'fetch',
      vi.fn(async () => new Response(null, { status: 204 }))
    );
    const viewport = scrollHost();
    const originalOffsetHeight = Object.getOwnPropertyDescriptor(
      HTMLElement.prototype,
      'offsetHeight'
    );
    Object.defineProperty(HTMLElement.prototype, 'offsetHeight', {
      configurable: true,
      get(this: HTMLElement) {
        if (this.hasAttribute('data-index')) return 64;
        if (this.hasAttribute('data-scroll-area-viewport')) return 640;
        return 0;
      }
    });
    const groups = detailGroups(100, 50);
    const songs = groups.flatMap((group) => group.albums.flatMap((album) => album.songs));
    const tracksStartedAt = performance.now();
    const trackAccumulator = new SvelteMap<number, (typeof songs)[number]>();
    for (const song of songs) {
      if (
        recordLabels(song.label).some((label) => label.toLowerCase() === 'synthetic detail label')
      ) {
        trackAccumulator.set(song.id, song);
      }
    }
    const trackDerivationMs = performance.now() - tracksStartedAt;
    const artistsStartedAt = performance.now();
    const artistAccumulator = new SvelteMap<string, string>();
    for (const song of trackAccumulator.values()) {
      for (const artist of recordLabels(song.artists || song.artist)) {
        artistAccumulator.set(artist.toLowerCase(), artist);
      }
    }
    [...artistAccumulator.values()].sort((a, b) => a.localeCompare(b));
    const artistDerivationMs = performance.now() - artistsStartedAt;
    const startedAt = performance.now();
    const component = mount(LabelPage, {
      target: viewport,
      props: {
        groups: groups as unknown as ReturnType<typeof groupByLabel>,
        requested: 'Synthetic detail label',
        loading: false,
        error: null,
        retry: () => {}
      }
    });
    const mountMs = performance.now() - startedAt;
    await settle();

    const virtualLists = [...viewport.querySelectorAll<HTMLElement>('[data-virtual-count]')];
    const counts = virtualLists.map((list) => Number(list.dataset.virtualCount));
    const mountedItems = virtualLists.map(
      (list) => list.querySelectorAll('[data-virtual-item]').length
    );
    console.info(
      '[synthetic-label-detail-5000] mounted',
      JSON.stringify({
        albums: 100,
        tracks: 5000,
        artists: 100,
        mountMs: Number(mountMs.toFixed(1)),
        derivedTrackWorkMs: Number(trackDerivationMs.toFixed(1)),
        derivedArtistWorkMs: Number(artistDerivationMs.toFixed(1)),
        logicalListCounts: counts,
        mountedItems,
        imageSources: viewport.querySelectorAll('img[src]').length
      })
    );
    expect(counts).toEqual([100, 5000, 100]);
    expect(mountedItems.every((count) => count < 100)).toBe(true);

    await unmount(component);
    if (originalOffsetHeight) {
      Object.defineProperty(HTMLElement.prototype, 'offsetHeight', originalOffsetHeight);
    } else {
      Reflect.deleteProperty(HTMLElement.prototype, 'offsetHeight');
    }
    viewport.remove();
  }, 20_000);

  it('mounts a bounded portrait window and never walks the full catalog', async () => {
    const pending: ((value: LabelPortraitPage) => void)[] = [];
    const fetchPage: LabelPortraitFetch = vi.fn(
      (_query, _signal) => new Promise<LabelPortraitPage>((resolve) => pending.push(resolve))
    );
    const loader = createLabelPortraitLoader(fetchPage);
    const viewport = scrollHost();
    const originalOffsetHeight = Object.getOwnPropertyDescriptor(
      HTMLElement.prototype,
      'offsetHeight'
    );
    Object.defineProperty(HTMLElement.prototype, 'offsetHeight', {
      configurable: true,
      get(this: HTMLElement) {
        if (this.hasAttribute('data-index')) return 220;
        if (this.hasAttribute('data-scroll-area-viewport')) return 640;
        return 0;
      }
    });

    const component = mount(LabelPage, {
      target: viewport,
      props: {
        groups: labels(5000),
        loading: false,
        error: null,
        retry: () => {},
        loadPortrait: loader.load
      }
    });
    await settle();

    const cards = viewport.querySelectorAll('a.tile');
    const images = viewport.querySelectorAll('img[src]');
    console.info(
      '[large-label-fixture] initial',
      JSON.stringify({
        items: 5000,
        cards: cards.length,
        images: images.length,
        requests: pending.length
      })
    );
    expect(cards.length).toBeGreaterThan(0);
    expect(cards.length).toBeLessThanOrEqual(100);
    expect(images.length).toBeLessThanOrEqual(100);
    expect(pending.length).toBe(4);
    expect(fetchPage).toHaveBeenCalledTimes(4);
    for (const [query] of vi.mocked(fetchPage).mock.calls) {
      expect(query.pageSize).toBe(200);
      expect(query.q).toMatch(/^Label /);
      expect('page' in query).toBe(false);
    }

    const search = viewport.querySelector<HTMLInputElement>('input[type="search"]')!;
    const setSearch = Object.getOwnPropertyDescriptor(HTMLInputElement.prototype, 'value')!.set!;
    setSearch.call(search, 'Label 04999');
    search.dispatchEvent(new Event('input', { bubbles: true }));
    await settle();
    expect(viewport.querySelectorAll('a.tile')).toHaveLength(1);
    expect(viewport.textContent).toContain('Label 04999');
    expect(fetchPage).toHaveBeenCalledTimes(5);

    await unmount(component);
    loader.destroy();
    if (originalOffsetHeight) {
      Object.defineProperty(HTMLElement.prototype, 'offsetHeight', originalOffsetHeight);
    } else {
      Reflect.deleteProperty(HTMLElement.prototype, 'offsetHeight');
    }
  });

  it('keeps the label shell available while profiles load and ignores a stale route response', async () => {
    const pending = new Map<string, (response: Response) => void>();
    vi.stubGlobal(
      'fetch',
      vi.fn((input: RequestInfo | URL) => {
        const name = new URL(String(input), 'http://localhost').searchParams.get('name') ?? '';
        return new Promise<Response>((resolve) => pending.set(name, resolve));
      })
    );
    const oldAlbum = {
      key: 'old-album',
      title: 'Old record',
      artist: 'Old artist',
      year: 2001,
      releaseDate: '2001-01-01',
      label: 'Old label',
      coverUrl: null,
      songs: []
    } as unknown as AlbumSummary;
    const newAlbum = {
      ...oldAlbum,
      key: 'new-album',
      title: 'New record',
      artist: 'New artist',
      label: 'New label'
    };
    const viewport = scrollHost();
    const component = mount(LabelPageHarness, {
      target: viewport,
      props: {
        groups: [
          { name: 'Old label', albums: [oldAlbum] },
          { name: 'New label', albums: [newAlbum] }
        ]
      }
    });
    await settle();
    expect(pending.has('Old label')).toBe(true);
    expect(viewport.textContent).toContain('Old record');
    expect(viewport.textContent).toContain('In your library');

    viewport.querySelector('button')?.dispatchEvent(new MouseEvent('click', { bubbles: true }));
    flushSync();
    await settle();
    expect(pending.has('New label')).toBe(true);
    expect(viewport.textContent).toContain('New record');
    expect(viewport.textContent).toContain('All labels');

    pending.get('Old label')!(
      new Response(JSON.stringify(profile('Old label', 'stale old profile')), {
        status: 200,
        headers: { 'content-type': 'application/json' }
      })
    );
    await settle();
    expect(viewport.textContent).not.toContain('stale old profile');
    expect(viewport.textContent).toContain('New record');

    pending.get('New label')!(
      new Response(JSON.stringify(profile('New label', 'current profile')), {
        status: 200,
        headers: { 'content-type': 'application/json' }
      })
    );
    await settle();
    expect(viewport.textContent).toContain('current profile');
    await unmount(component);
  });
});
