import {
  fetchStats,
  fetchSongs,
  fetchAlbums,
  fetchQualityOverview,
  fetchQualityProgress,
  fetchDuplicates,
  type ApiStats,
  type ApiSong,
  type AlbumSummaryDto,
  type QualityOverview,
  type QualityProgress,
  type DuplicatesResponse
} from '#lib/api-client.ts';
import { publishInboxQueueCount } from '#lib/stores/nav-badges.svelte.ts';

/** Data owned by one Pipeline page. A poll stays in flight until every request settles. */
export function createPipelineHomeData(isAdmin: () => boolean) {
  const data = $state({
    stats: null as ApiStats | null,
    songs: null as ApiSong[] | null,
    albums: null as AlbumSummaryDto[] | null,
    quality: null as QualityOverview | null,
    progress: null as QualityProgress | null,
    duplicates: null as DuplicatesResponse | null,
    status: {
      stats: 'pending',
      songs: 'pending',
      albums: 'pending',
      quality: 'pending',
      progress: 'pending',
      duplicates: 'pending'
    } as Record<
      'stats' | 'songs' | 'albums' | 'quality' | 'progress' | 'duplicates',
      'pending' | 'ready' | 'error'
    >
  });
  let inFlight = false;
  let destroyed = false;

  async function receive<T>(
    key: keyof typeof data.status,
    request: Promise<T>,
    publish: (value: T) => void
  ) {
    try {
      const value = await request;
      if (destroyed) return;
      publish(value);
      data.status[key] = 'ready';
    } catch {
      if (!destroyed) data.status[key] = 'error';
    }
  }

  async function load() {
    if (inFlight || destroyed) return;
    inFlight = true;
    try {
      await Promise.all([
        receive('stats', fetchStats(), (value) => {
          data.stats = value;
        }),
        receive('songs', fetchSongs(), (value) => {
          data.songs = value;
        }),
        receive('albums', fetchAlbums(), (value) => {
          data.albums = value;
        }),
        receive('quality', fetchQualityOverview(), (value) => {
          data.quality = value;
          publishInboxQueueCount('ai', value.aiFlaggedCount);
        }),
        receive('progress', isAdmin() ? fetchQualityProgress() : Promise.resolve(null), (value) => {
          data.progress = value;
        }),
        receive('duplicates', fetchDuplicates(), (value) => {
          data.duplicates = value;
          publishInboxQueueCount('dupes', (value.duplicateGroups ?? []).length);
        })
      ]);
    } finally {
      inFlight = false;
    }
  }
  return {
    data,
    load,
    destroy() {
      destroyed = true;
    }
  };
}
