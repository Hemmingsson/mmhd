// @vitest-environment jsdom
import { flushSync, mount, unmount } from 'svelte';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';

const api = vi.hoisted(() => ({
  fetchSpotifyStatus: vi.fn(),
  fetchSpotifyCredentials: vi.fn(),
  fetchSpotifyLikedSongs: vi.fn(),
  fetchSpotifyPlaylists: vi.fn(),
  fetchSpotifyPlaylistTracks: vi.fn(),
  fetchSpotifyConnectUrl: vi.fn(),
  disconnectSpotify: vi.fn(),
  addWishlistSource: vi.fn()
}));

vi.mock('#lib/api-client.ts', async (importOriginal) => ({
  ...(await importOriginal<typeof import('#lib/api-client.ts')>()),
  ...api
}));
vi.mock('svelte-sonner', () => ({ toast: { success: vi.fn(), error: vi.fn() } }));
vi.mock('#lib/navigation/replace-url.ts', () => ({ replaceUrl: vi.fn() }));

import SpotifyPage from './(app)/spotify/+page.svelte';
import { navigate } from '#lib/testing/mounted-page-state.svelte.ts';

const eligible = () => ({
  connected: true,
  hasCredentials: true,
  tokenExpired: false,
  coordinator: {
    isCoolingDown: false,
    cooldownUntil: null,
    reason: null,
    queuedPermits: 0,
    inFlight: 0
  },
  collectionReads: { deferredReads: 0, nextEligibleAt: null }
});
const cooling = () => ({
  ...eligible(),
  coordinator: {
    isCoolingDown: true,
    cooldownUntil: '2030-01-01T00:00:00Z',
    reason: 'rate_limited' as const,
    queuedPermits: 0,
    inFlight: 0
  },
  collectionReads: { deferredReads: 1, nextEligibleAt: '2030-01-01T00:00:00Z' }
});
const track = (id: number) => ({
  spotifyId: `spotify-${id}`,
  title: `Track ${id}`,
  artist: 'Test Artist',
  album: 'Test Album',
  durationMs: 180_000,
  addedAt: '2025-01-01T00:00:00Z',
  imageUrl: null,
  match: null
});
const playlist = {
  spotifyId: 'playlist-1',
  name: 'Known playlist',
  ownerName: 'Owner',
  description: null,
  imageUrl: null,
  trackCount: 100,
  isOwned: true,
  isCollaborative: false
};
const pageResult = (offset: number, count: number) => ({
  items: Array.from({ length: count }, (_, i) => track(offset + i + 1)),
  total: 100,
  offset
});

async function settle() {
  for (let i = 0; i < 5; i++) await Promise.resolve();
  flushSync();
  for (let i = 0; i < 2; i++) await Promise.resolve();
}

async function pollNow() {
  Object.defineProperty(document, 'visibilityState', { configurable: true, value: 'hidden' });
  document.dispatchEvent(new Event('visibilitychange'));
  Object.defineProperty(document, 'visibilityState', { configurable: true, value: 'visible' });
  document.dispatchEvent(new Event('visibilitychange'));
  await settle();
}

describe('mounted Spotify page health behavior', () => {
  let mounted: ReturnType<typeof mount> | undefined;

  beforeEach(() => {
    vi.useFakeTimers();
    api.fetchSpotifyStatus.mockResolvedValue(eligible());
    api.fetchSpotifyCredentials.mockResolvedValue({ clientId: 'client', hasClientSecret: true });
    api.fetchSpotifyLikedSongs.mockImplementation(async (offset: number) => pageResult(offset, 50));
    api.fetchSpotifyPlaylists.mockResolvedValue({ items: [playlist] });
    api.fetchSpotifyPlaylistTracks.mockImplementation(async (_id: string, offset: number) =>
      pageResult(offset, 50)
    );
  });

  afterEach(() => {
    if (mounted) unmount(mounted);
    mounted = undefined;
  });

  it('loads once after cooldown eligibility, then health-only polls preserve the page and loaded tracks', async () => {
    api.fetchSpotifyStatus.mockResolvedValueOnce(cooling()).mockResolvedValue(eligible());
    mounted = mount(SpotifyPage, { target: document.body });
    await settle();
    expect(api.fetchSpotifyLikedSongs).not.toHaveBeenCalled();

    await pollNow();
    expect(api.fetchSpotifyLikedSongs).toHaveBeenCalledTimes(1);
    expect(document.body.textContent).toContain('Track 1');

    [...document.body.querySelectorAll<HTMLButtonElement>('button')]
      .find((button) => button.textContent?.trim() === '2')
      ?.click();
    await settle();
    expect(api.fetchSpotifyLikedSongs).toHaveBeenCalledTimes(2);
    expect(api.fetchSpotifyLikedSongs).toHaveBeenLastCalledWith(50, 50);
    expect.soft(document.body.textContent).toContain('Track 51');

    await pollNow();
    expect.soft(api.fetchSpotifyLikedSongs).toHaveBeenCalledTimes(2);
    expect(document.body.textContent).toContain('Track 51');
    expect.soft(document.body.textContent).not.toContain('Checking the Spotify connection');
    expect.soft(api.fetchSpotifyPlaylists).toHaveBeenCalledTimes(1);
  });

  it('preserves appended mobile tracks across health polls', async () => {
    const originalMatchMedia = window.matchMedia;
    vi.spyOn(window, 'matchMedia').mockImplementation((query) => ({
      ...originalMatchMedia(query),
      matches: query.includes('max-width: 767px')
    }));
    mounted = mount(SpotifyPage, { target: document.body });
    await settle();
    const more = [...document.body.querySelectorAll<HTMLButtonElement>('button')].find(
      (button) => button.textContent?.trim() === 'Load more'
    );
    expect(more).toBeDefined();
    more?.click();
    await settle();
    expect(api.fetchSpotifyLikedSongs).toHaveBeenCalledTimes(2);
    expect(document.body.textContent).toContain('Track 1');
    expect(document.body.textContent).toContain('Track 51');
    await pollNow();
    expect(api.fetchSpotifyLikedSongs).toHaveBeenCalledTimes(2);
    expect(document.body.textContent).toContain('Track 1');
    expect(document.body.textContent).toContain('Track 51');
  });

  it('shows cooldown and suppresses playlist detail reads until eligibility, retaining loaded detail', async () => {
    mounted = mount(SpotifyPage, { target: document.body });
    await settle();
    navigate('/spotify?tab=playlists');
    await settle();
    expect(api.fetchSpotifyPlaylists).toHaveBeenCalledTimes(1);

    api.fetchSpotifyStatus.mockResolvedValueOnce(cooling());
    await pollNow();
    expect(document.body.textContent).toContain('Spotify asked this app to slow down');
    const detailReadsBeforeNavigation = api.fetchSpotifyPlaylistTracks.mock.calls.length;
    navigate('/spotify?tab=playlists&playlist=playlist-1');
    await settle();

    expect.soft(document.body.textContent).toContain('Spotify asked this app to slow down');
    expect.soft(api.fetchSpotifyPlaylistTracks).toHaveBeenCalledTimes(detailReadsBeforeNavigation);

    api.fetchSpotifyStatus.mockResolvedValue(eligible());
    await pollNow();
    expect
      .soft(api.fetchSpotifyPlaylistTracks)
      .toHaveBeenCalledTimes(detailReadsBeforeNavigation + 1);
    expect.soft(document.body.textContent).toContain('Track 1');

    await pollNow();
    expect
      .soft(api.fetchSpotifyPlaylistTracks)
      .toHaveBeenCalledTimes(detailReadsBeforeNavigation + 1);
    expect(document.body.textContent).toContain('Track 1');
    [...document.body.querySelectorAll<HTMLButtonElement>('button')]
      .find((button) => button.textContent?.trim() === '2')
      ?.click();
    await settle();
    expect(document.body.textContent).toContain('Track 51');
    const reads = api.fetchSpotifyPlaylistTracks.mock.calls.length;
    api.fetchSpotifyStatus.mockResolvedValueOnce(cooling());
    await pollNow();
    [...document.body.querySelectorAll<HTMLButtonElement>('button')]
      .find((button) => button.textContent?.trim() === '1')
      ?.click();
    await settle();
    expect(api.fetchSpotifyPlaylistTracks).toHaveBeenCalledTimes(reads);
    api.fetchSpotifyStatus.mockResolvedValue(eligible());
    await pollNow();
    expect(api.fetchSpotifyPlaylistTracks).toHaveBeenCalledTimes(reads);
    expect(document.body.textContent).toContain('Track 51');
  });
});
