import { afterEach, describe, expect, it, vi } from 'vitest';
import type { ApiSong, EnrichmentDetail, SongQualityGradeView } from '#lib/api-client.ts';
import { createTimelineLoader, emptyTimeline } from './track-timeline-loader.ts';
const song = (id: number, title = `Track ${id}`) => ({ id, title }) as ApiSong;
const detail = (id: number) => ({ id }) as EnrichmentDetail;
const grade = { graded: false } as SongQualityGradeView;
function deferred<T>() {
  let resolve!: (value: T) => void;
  let reject!: (error: Error) => void;
  const promise = new Promise<T>((yes, no) => {
    resolve = yes;
    reject = no;
  });
  return { promise, resolve, reject };
}
const flush = async () => {
  for (let i = 0; i < 8; i++) await Promise.resolve();
};
function setup(cached?: ApiSong) {
  const songs = deferred<ApiSong[]>();
  const details = deferred<EnrichmentDetail>();
  const grades = deferred<SongQualityGradeView>();
  let state = emptyTimeline(0);
  const requests = {
    cachedSong: vi.fn((id: number) => (cached?.id === id ? cached : undefined)),
    songs: vi.fn(() => songs.promise),
    detail: vi.fn(() => details.promise),
    grade: vi.fn(() => grades.promise),
    publish: vi.fn((next: typeof state) => {
      state = next;
    })
  };
  return {
    loader: createTimelineLoader(requests),
    requests,
    songs,
    details,
    grades,
    get state() {
      return state;
    }
  };
}
afterEach(() => vi.useRealTimers());
describe('track timeline loading', () => {
  it('shows a warm song synchronously without requesting the library; detail and grade remain pending', async () => {
    const t = setup(song(1));
    const loading = t.loader.load(1);
    expect(t.state.song?.id).toBe(1);
    expect(t.state.songPending).toBe(false);
    expect(t.state.detailPending).toBe(true);
    expect(t.state.gradePending).toBe(true);
    expect(t.requests.songs).not.toHaveBeenCalled();
    t.details.resolve(detail(1));
    t.grades.resolve(grade);
    await loading;
  });
  it('publishes a cold song and detail independently while grade remains held', async () => {
    const t = setup();
    const loading = t.loader.load(1);
    t.songs.resolve([song(1)]);
    await flush();
    expect(t.state.song?.id).toBe(1);
    expect(t.state.detailPending).toBe(true);
    t.details.resolve(detail(1));
    await flush();
    expect(t.state.detail?.id).toBe(1);
    expect(t.state.detailPending).toBe(false);
    expect(t.state.gradePending).toBe(true);
    t.grades.resolve(grade);
    await loading;
    expect(t.state.gradePending).toBe(false);
  });
  it('ignores an older track response after switching identity', async () => {
    const t = setup();
    const oldDetail = deferred<EnrichmentDetail>();
    t.requests.detail.mockImplementationOnce(() => oldDetail.promise);
    const old = t.loader.load(1);
    const current = t.loader.load(2);
    t.songs.resolve([song(1), song(2)]);
    t.details.resolve(detail(2));
    t.grades.resolve(grade);
    await current;
    oldDetail.resolve(detail(1));
    await old;
    expect(t.state.id).toBe(2);
    expect(t.state.song?.id).toBe(2);
    expect(t.state.detail?.id).toBe(2);
  });
  it('ignores responses after leaving the page', async () => {
    const t = setup(song(1));
    const loading = t.loader.load(1);
    t.loader.cancel();
    const calls = t.requests.publish.mock.calls.length;
    t.songs.resolve([song(1)]);
    t.details.resolve(detail(1));
    t.grades.resolve(grade);
    await loading;
    expect(t.requests.publish).toHaveBeenCalledTimes(calls);
  });
  it('settles a missing cold track before optional requests', async () => {
    const t = setup();
    void t.loader.load(1);
    expect(t.state.error).toBeNull();
    t.songs.resolve([]);
    await flush();
    expect(t.state.songPending).toBe(false);
    expect(t.state.song).toBeNull();
    expect(t.state.error).toBe('This track is not in the library index.');
  });
  it('settles a cold song failure before optional requests', async () => {
    const t = setup();
    void t.loader.load(1);
    t.songs.reject(new Error('offline'));
    await flush();
    expect(t.state.songPending).toBe(false);
    expect(t.state.error).toBe('Could not load the track.');
  });
  it('reports optional failures explicitly without losing the song', async () => {
    const t = setup(song(1));
    const loading = t.loader.load(1);
    t.songs.resolve([song(1)]);
    t.details.reject(new Error('offline'));
    t.grades.reject(new Error('offline'));
    await loading;
    expect(t.state.song?.id).toBe(1);
    expect(t.state.error).toBeNull();
    expect(t.state.detailPending).toBe(false);
    expect(t.state.gradePending).toBe(false);
    expect(t.state.detailError).toBe(true);
    expect(t.state.gradeError).toBe(true);
  });
  it('refreshes the song after a mutation even when its warm copy exists', async () => {
    const t = setup(song(1, 'Old'));
    const loading = t.loader.load(1, true);
    expect(t.requests.songs).toHaveBeenCalledOnce();
    expect(t.state.song?.title).toBe('Old');
    t.songs.resolve([song(1, 'Refreshed')]);
    t.details.resolve(detail(1));
    t.grades.resolve(grade);
    await loading;
    expect(t.state.song?.title).toBe('Refreshed');
  });
  it('a new refresh supersedes earlier detail and grade for the same track', async () => {
    const t = setup(song(1));
    const oldDetail = deferred<EnrichmentDetail>();
    const oldGrade = deferred<SongQualityGradeView>();
    t.requests.detail.mockImplementationOnce(() => oldDetail.promise);
    t.requests.grade.mockImplementationOnce(() => oldGrade.promise);
    const old = t.loader.load(1);
    const refreshed = t.loader.load(1, true);
    t.songs.resolve([song(1, 'Fresh')]);
    t.details.resolve(detail(1));
    t.grades.resolve(grade);
    await refreshed;
    oldDetail.reject(new Error('older request failed'));
    oldGrade.resolve({ graded: true, score: 10 } as SongQualityGradeView);
    await old;
    expect(t.state.song?.title).toBe('Fresh');
    expect(t.state.detailError).toBe(false);
    expect(t.state.grade?.graded).toBe(false);
  });
  it('a refresh confirms removal rather than retaining the warm song', async () => {
    const t = setup(song(1));
    const loading = t.loader.load(1, true);
    t.songs.resolve([]);
    t.details.resolve(detail(1));
    t.grades.resolve(grade);
    await loading;
    expect(t.state.song).toBeNull();
    expect(t.state.error).toBe('This track is not in the library index.');
  });
  it('a failed refresh retains the known song with an explicit error', async () => {
    const t = setup(song(1));
    const loading = t.loader.load(1, true);
    t.songs.reject(new Error('offline'));
    t.details.resolve(detail(1));
    t.grades.resolve(grade);
    await loading;
    expect(t.state.song?.id).toBe(1);
    expect(t.state.error).toBe('Could not refresh the track.');
  });
  it('controlled delay: warm hero and detail do not wait for the 1000ms grade', async () => {
    vi.useFakeTimers();
    const t = setup(song(1));
    let heroAt: number | null = null;
    let detailAt: number | null = null;
    const started = Date.now();
    t.requests.publish.mockImplementation((next) => {
      if (next.song && heroAt === null) heroAt = Date.now() - started;
      if (next.detail && detailAt === null) detailAt = Date.now() - started;
    });
    const loading = t.loader.load(1);
    setTimeout(() => t.songs.resolve([song(1)]), 50);
    setTimeout(() => t.details.resolve(detail(1)), 200);
    setTimeout(() => t.grades.resolve(grade), 1000);
    await vi.advanceTimersByTimeAsync(1000);
    await loading;
    console.log(
      JSON.stringify({
        controlledDelay: { songsMs: 50, detailMs: 200, gradeMs: 1000 },
        heroAt,
        detailAt,
        songsRequests: t.requests.songs.mock.calls.length
      })
    );
    expect(heroAt).toBe(0);
    expect(detailAt).toBe(200);
  });
});
