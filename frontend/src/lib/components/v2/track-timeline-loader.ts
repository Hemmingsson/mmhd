import type { ApiSong, EnrichmentDetail, SongQualityGradeView } from '#lib/api-client.ts';

export interface TimelineData {
  id: number;
  song: ApiSong | null;
  detail: EnrichmentDetail | null;
  grade: SongQualityGradeView | null;
  songPending: boolean;
  detailPending: boolean;
  gradePending: boolean;
  error: string | null;
  detailError: boolean;
  gradeError: boolean;
}

export function emptyTimeline(id: number): TimelineData {
  return {
    id,
    song: null,
    detail: null,
    grade: null,
    songPending: true,
    detailPending: true,
    gradePending: true,
    error: null,
    detailError: false,
    gradeError: false
  };
}

interface TimelineRequests {
  cachedSong: (id: number) => ApiSong | undefined;
  songs: () => Promise<ApiSong[]>;
  detail: (id: number) => Promise<EnrichmentDetail>;
  grade: (id: number) => Promise<SongQualityGradeView>;
  publish: (data: TimelineData) => void;
}

/** One timeline's requests: optional sections publish independently; leaving or reloading invalidates old answers. */
export function createTimelineLoader(requests: TimelineRequests) {
  let generation = 0;
  async function load(id: number, refresh = false) {
    const token = ++generation;
    const state = emptyTimeline(id);
    state.song = requests.cachedSong(id) ?? null;
    state.songPending = state.song === null;
    const publish = () => {
      if (token === generation) requests.publish({ ...state });
    };
    publish();
    await Promise.all([
      state.song && !refresh
        ? Promise.resolve()
        : requests
            .songs()
            .then(
              (songs) => {
                state.song = songs.find((s) => s.id === id) ?? null;
                state.error = state.song ? null : 'This track is not in the library index.';
              },
              () => {
                state.error = state.song
                  ? 'Could not refresh the track.'
                  : 'Could not load the track.';
              }
            )
            .finally(() => {
              state.songPending = false;
              publish();
            }),
      requests
        .detail(id)
        .then(
          (value) => {
            state.detail = value;
          },
          () => {
            state.detailError = true;
          }
        )
        .finally(() => {
          state.detailPending = false;
          publish();
        }),
      requests
        .grade(id)
        .then(
          (value) => {
            state.grade = value;
          },
          () => {
            state.gradeError = true;
          }
        )
        .finally(() => {
          state.gradePending = false;
          publish();
        })
    ]);
  }
  return {
    load,
    cancel: () => {
      generation++;
    }
  };
}
