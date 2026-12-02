import { afterEach, describe, expect, it, vi } from 'vitest';
import * as api from '#lib/api-client.ts';
import { publishInboxQueueCount } from '#lib/stores/nav-badges.svelte.ts';
import { createPipelineHomeData } from './pipeline-home-data.svelte';

vi.mock('#lib/stores/nav-badges.svelte.ts', () => ({ publishInboxQueueCount: vi.fn() }));
vi.mock('#lib/api-client.ts', () => ({
  fetchStats: vi.fn(),
  fetchSongs: vi.fn(),
  fetchAlbums: vi.fn(),
  fetchQualityOverview: vi.fn(),
  fetchQualityProgress: vi.fn(),
  fetchDuplicates: vi.fn()
}));
function held<T>() {
  let resolve!: (value: T) => void;
  let reject!: (reason: unknown) => void;
  const promise = new Promise<T>((yes, no) => {
    resolve = yes;
    reject = no;
  });
  return { promise, resolve, reject };
}
function requests() {
  const stats = held<Awaited<ReturnType<typeof api.fetchStats>>>();
  const songs = held<Awaited<ReturnType<typeof api.fetchSongs>>>();
  const albums = held<Awaited<ReturnType<typeof api.fetchAlbums>>>();
  const quality = held<Awaited<ReturnType<typeof api.fetchQualityOverview>>>();
  const progress = held<Awaited<ReturnType<typeof api.fetchQualityProgress>>>();
  const duplicates = held<Awaited<ReturnType<typeof api.fetchDuplicates>>>();
  vi.mocked(api.fetchStats).mockReturnValue(stats.promise);
  vi.mocked(api.fetchSongs).mockReturnValue(songs.promise);
  vi.mocked(api.fetchAlbums).mockReturnValue(albums.promise);
  vi.mocked(api.fetchQualityOverview).mockReturnValue(quality.promise);
  vi.mocked(api.fetchQualityProgress).mockReturnValue(progress.promise);
  vi.mocked(api.fetchDuplicates).mockReturnValue(duplicates.promise);
  return { stats, songs, albums, quality, progress, duplicates };
}
const flush = async () => {
  for (let i = 0; i < 6; i++) await Promise.resolve();
};
afterEach(() => {
  vi.clearAllMocks();
  vi.useRealTimers();
});

describe('Pipeline page data publication', () => {
  it('publishes core data and badges before held quality and progress responses', async () => {
    const r = requests();
    const page = createPipelineHomeData(() => true);
    void page.load();
    r.stats.resolve({ tracks: { total: 12 } } as Awaited<ReturnType<typeof api.fetchStats>>);
    r.songs.resolve([]);
    r.albums.resolve([]);
    await flush();
    expect(page.data.stats?.tracks?.total).toBe(12);
    expect(page.data.songs).toEqual([]);
    expect(page.data.albums).toEqual([]);
    expect(page.data.status.quality).toBe('pending');
    expect(page.data.status.duplicates).toBe('pending');
    expect(page.data.duplicates).toBeNull();
    r.duplicates.resolve({ totalDuplicates: 3, duplicateGroups: [{}, {}] } as Awaited<
      ReturnType<typeof api.fetchDuplicates>
    >);
    await flush();
    expect(publishInboxQueueCount).toHaveBeenCalledWith('dupes', 2);
    r.quality.resolve({ aiFlaggedCount: 4 } as Awaited<
      ReturnType<typeof api.fetchQualityOverview>
    >);
    await flush();
    expect(publishInboxQueueCount).toHaveBeenCalledWith('ai', 4);
    expect(page.data.status.progress).toBe('pending');
    r.progress.reject(new Error('unconfigured'));
    await flush();
    page.destroy();
  });
  it('keeps failures unknown, retries, and skips admin requests for non-admins', async () => {
    const r = requests();
    const page = createPipelineHomeData(() => false);
    const load = page.load();
    r.stats.reject(new Error('offline'));
    r.songs.reject(new Error('offline'));
    r.albums.reject(new Error('offline'));
    r.quality.reject(new Error('unconfigured'));
    r.duplicates.reject(new Error('offline'));
    await load;
    expect(page.data.songs).toBeNull();
    expect(page.data.albums).toBeNull();
    expect(page.data.status.songs).toBe('error');
    expect(page.data.status.albums).toBe('error');
    expect(api.fetchQualityProgress).not.toHaveBeenCalled();
    const next = requests();
    const retry = page.load();
    next.songs.resolve([]);
    next.albums.resolve([]);
    await flush();
    expect(page.data.status.songs).toBe('ready');
    expect(page.data.songs).toEqual([]);
    next.stats.reject(new Error('offline'));
    next.quality.reject(new Error('unconfigured'));
    next.duplicates.reject(new Error('offline'));
    await retry;
    page.destroy();
  });
  it('skips overlapping polls and ignores data and badge publication after destruction', async () => {
    const r = requests();
    const page = createPipelineHomeData(() => false);
    const load = page.load();
    await page.load();
    expect(api.fetchStats).toHaveBeenCalledTimes(1);
    page.destroy();
    r.songs.resolve([]);
    r.albums.resolve([]);
    r.stats.resolve({} as Awaited<ReturnType<typeof api.fetchStats>>);
    r.quality.resolve({ aiFlaggedCount: 8 } as Awaited<
      ReturnType<typeof api.fetchQualityOverview>
    >);
    r.duplicates.resolve({ duplicateGroups: [] } as unknown as Awaited<
      ReturnType<typeof api.fetchDuplicates>
    >);
    await load;
    expect(page.data.stats).toBeNull();
    expect(publishInboxQueueCount).not.toHaveBeenCalled();
    await page.load();
    expect(api.fetchStats).toHaveBeenCalledTimes(1);
  });
  it('retains successful data and badges when a later refresh fails', async () => {
    const r = requests();
    const page = createPipelineHomeData(() => false);
    const load = page.load();
    r.stats.resolve({ tracks: { total: 12 } } as Awaited<ReturnType<typeof api.fetchStats>>);
    r.songs.resolve([]);
    r.albums.resolve([]);
    r.quality.resolve({ aiFlaggedCount: 4 } as Awaited<
      ReturnType<typeof api.fetchQualityOverview>
    >);
    r.duplicates.resolve({ duplicateGroups: [] } as unknown as Awaited<
      ReturnType<typeof api.fetchDuplicates>
    >);
    await load;
    vi.mocked(publishInboxQueueCount).mockClear();
    const next = requests();
    const refresh = page.load();
    next.stats.reject(new Error('offline'));
    next.songs.reject(new Error('offline'));
    next.albums.reject(new Error('offline'));
    next.quality.reject(new Error('offline'));
    next.duplicates.reject(new Error('offline'));
    await refresh;
    expect(page.data.stats?.tracks?.total).toBe(12);
    expect(page.data.songs).toEqual([]);
    expect(page.data.status.songs).toBe('error');
    expect(page.data.status.quality).toBe('error');
    expect(publishInboxQueueCount).not.toHaveBeenCalled();
    page.destroy();
  });
  it('measures readiness with 40ms core and 1200ms quality responses', async () => {
    vi.useFakeTimers();
    const r = requests();
    const page = createPipelineHomeData(() => false);
    const started = Date.now();
    const load = page.load();
    setTimeout(() => {
      r.stats.resolve({ tracks: { total: 12 } } as Awaited<ReturnType<typeof api.fetchStats>>);
      r.songs.resolve([]);
      r.albums.resolve([]);
      r.duplicates.resolve({ duplicateGroups: [] } as unknown as Awaited<
        ReturnType<typeof api.fetchDuplicates>
      >);
    }, 40);
    setTimeout(() => r.quality.reject(new Error('unconfigured')), 1200);
    await vi.advanceTimersByTimeAsync(40);
    const ready = page.data.stats === null ? null : Date.now() - started;
    await vi.advanceTimersByTimeAsync(1160);
    await load;
    console.info(
      `Controlled pipeline readiness: ${ready ?? 1200}ms; all responses settled: ${Date.now() - started}ms`
    );
    expect(ready).toBe(40);
    page.destroy();
  });
});
