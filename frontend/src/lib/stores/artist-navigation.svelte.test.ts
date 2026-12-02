import { beforeEach, describe, expect, it, vi } from 'vitest';

const api = vi.hoisted(() => ({
  fetchFollowing: vi.fn(),
  fetchArtistSuggestions: vi.fn(),
  fetchArtistDiscography: vi.fn(),
  followArtist: vi.fn(),
  unfollowArtist: vi.fn(),
  updateFollow: vi.fn(),
  acquireArtistReleases: vi.fn(),
  chooseArtistCatalog: vi.fn()
}));
vi.mock('#lib/api-client.ts', async (original) => ({ ...(await original<object>()), ...api }));

function deferred<T>() {
  let resolve!: (value: T) => void;
  const promise = new Promise<T>((done) => {
    resolve = done;
  });
  return { promise, resolve };
}

beforeEach(() => {
  vi.resetModules();
  vi.clearAllMocks();
});

describe('independent artist shelves', () => {
  it('shows following as soon as it arrives while suggestions are still pending', async () => {
    const suggestions = deferred<[]>();
    api.fetchFollowing.mockResolvedValue({ follows: [{ id: 1, name: 'Abel' }] });
    api.fetchArtistSuggestions.mockReturnValue(suggestions.promise);
    const { artistShelves } = await import('./artist-shelves.svelte.ts');
    const loading = artistShelves.load();
    await vi.waitFor(() => expect(artistShelves.follows?.[0]?.name).toBe('Abel'), { timeout: 100 });
    expect(artistShelves.suggestions).toBeNull();
    suggestions.resolve([]);
    await loading;
  });

  it('shows suggestions while following is pending, and ignores superseded responses', async () => {
    const oldFollowing = deferred<{ follows: [] }>();
    api.fetchFollowing
      .mockReturnValueOnce(oldFollowing.promise)
      .mockResolvedValue({ follows: [{ id: 2, name: 'New' }] });
    api.fetchArtistSuggestions.mockResolvedValue([{ artist: 'Suggested' }]);
    const { artistShelves } = await import('./artist-shelves.svelte.ts');
    const old = artistShelves.load();
    await vi.waitFor(() => expect(artistShelves.suggestions?.[0]?.artist).toBe('Suggested'), {
      timeout: 100
    });
    await artistShelves.load();
    oldFollowing.resolve({ follows: [] });
    await old;
    expect(artistShelves.follows?.[0]?.name).toBe('New');
  });
});

describe('artist identity', () => {
  it('clears the previous artist immediately and ignores its delayed response', async () => {
    const old = deferred<unknown>();
    api.fetchArtistDiscography
      .mockReturnValueOnce(old.promise)
      .mockResolvedValue({ artist: 'New', catalog: {}, releases: [], follow: null });
    const { ArtistPageState } = await import('./artist-page.svelte.ts');
    const state = new ArtistPageState();
    const first = state.load('Old');
    const second = state.load('New');
    expect(state.artist).toBe('New');
    expect(state.data).toBeNull();
    expect(state.loading).toBe(true);
    await second;
    old.resolve({ artist: 'Old' });
    await first;
    expect(state.data?.artist).toBe('New');
  });

  it('does not return to an old artist when a catalog choice finishes after navigation', async () => {
    const choice = deferred<undefined>();
    api.chooseArtistCatalog.mockReturnValue(choice.promise);
    api.fetchArtistDiscography.mockImplementation(async (artist) => ({
      artist,
      catalog: {},
      releases: [],
      follow: null
    }));
    const { ArtistPageState } = await import('./artist-page.svelte.ts');
    const state = new ArtistPageState();
    await state.load('Old');
    const choosing = state.choose('1');
    await state.load('New');
    choice.resolve(undefined);
    await choosing;
    expect(state.artist).toBe('New');
    expect(state.data?.artist).toBe('New');
  });
});
