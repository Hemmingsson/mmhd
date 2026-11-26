import { fetchCatalogLabels } from '#lib/catalog/api.ts';
import { API_PREFIX } from '#lib/library-requests.ts';

const PAGE_SIZE = 200;
const MAX_IN_FLIGHT = 4;
const MAX_CACHED = 128;

export type LabelPortraitPage = Awaited<ReturnType<typeof fetchCatalogLabels>>;
export type LabelPortraitFetch = (
  query: { q: string; pageSize: number },
  signal: AbortSignal
) => Promise<LabelPortraitPage>;
export type LabelPortraitRequest = {
  promise: Promise<string | null>;
  release: () => void;
};

type Job = {
  name: string;
  key: string;
  resolve: (url: string | null) => void;
  promise: Promise<string | null>;
  controller: AbortController;
  state: 'queued' | 'running' | 'done';
  consumers: number;
  releaseToken: number;
};

function identityKey(value: string): string {
  return value
    .trim()
    .normalize('NFD')
    .replace(/\p{Diacritic}/gu, '')
    .toLocaleLowerCase();
}

function imageUrl(url: string | null): string | null {
  if (!url) return null;
  return url.startsWith('/api/catalog/images/') ? API_PREFIX + url : url;
}

/**
 * Route-scoped, demand-driven label portrait lookup. The list virtualizer mounts only nearby
 * tiles; this queue caps concurrent lookups and drops work as soon as its last tile unmounts.
 */
export function createLabelPortraitLoader(
  fetchPage: LabelPortraitFetch = (query, signal) => fetchCatalogLabels(query, signal)
) {
  const cache = new Map<string, Job>();
  const queue: Job[] = [];
  const running = new Set<Job>();
  let active = 0;
  let destroyed = false;
  let drainScheduled = false;

  function scheduleDrain() {
    if (destroyed || drainScheduled) return;
    drainScheduled = true;
    queueMicrotask(() => {
      drainScheduled = false;
      drain();
    });
  }

  function settle(job: Job, url: string | null) {
    if (job.state === 'done') return;
    job.state = 'done';
    job.resolve(url);
  }

  function trimCache() {
    for (const [key, job] of cache) {
      if (cache.size <= MAX_CACHED) break;
      if (job.state === 'done' && job.consumers === 0) cache.delete(key);
    }
  }

  async function run(job: Job) {
    try {
      const page = await fetchPage({ q: job.name, pageSize: PAGE_SIZE }, job.controller.signal);
      // q is a contains search. Only use a portrait if the complete result set proves the
      // normalized display name belongs to exactly one catalog identity.
      if (page.total > PAGE_SIZE) {
        settle(job, null);
        return;
      }
      const exact = page.items.filter((label) => identityKey(label.name) === job.key);
      settle(job, exact.length === 1 ? imageUrl(exact[0].thumbnailUrl) : null);
    } catch {
      settle(job, null);
    } finally {
      if (running.delete(job)) active--;
      trimCache();
      drain();
    }
  }

  function drain() {
    if (destroyed) return;
    while (active < MAX_IN_FLIGHT && queue.length > 0) {
      const job = queue.shift()!;
      if (job.state === 'done' || job.consumers === 0) continue;
      job.state = 'running';
      active++;
      running.add(job);
      void run(job);
    }
  }

  function load(name: string): LabelPortraitRequest {
    const key = identityKey(name);
    let job = cache.get(key);
    if (!job && !destroyed && key) {
      let resolve!: (url: string | null) => void;
      const promise = new Promise<string | null>((done) => (resolve = done));
      job = {
        name: name.trim(),
        key,
        resolve,
        promise,
        controller: new AbortController(),
        state: 'queued',
        consumers: 0,
        releaseToken: 0
      };
      cache.set(key, job);
      queue.push(job);
    }

    if (!job) return { promise: Promise.resolve(null), release() {} };
    job.consumers++;
    job.releaseToken++;
    trimCache();
    drain();
    let released = false;
    return {
      promise: job.promise,
      release() {
        if (released) return;
        released = true;
        job!.consumers--;
        if (job!.consumers > 0) return;
        const releaseToken = ++job!.releaseToken;
        queueMicrotask(() => {
          if (job!.consumers > 0 || job!.releaseToken !== releaseToken) return;
          if (job!.state === 'queued') {
            const index = queue.indexOf(job!);
            if (index >= 0) queue.splice(index, 1);
            settle(job!, null);
            if (cache.get(key) === job) cache.delete(key);
          } else if (job!.state === 'running') {
            job!.controller.abort();
            settle(job!, null);
            if (running.delete(job!)) active--;
            if (cache.get(key) === job) cache.delete(key);
            scheduleDrain();
          }
          trimCache();
        });
      }
    };
  }

  function destroy() {
    if (destroyed) return;
    destroyed = true;
    for (const job of queue.splice(0)) settle(job, null);
    for (const job of running) {
      job.controller.abort();
      settle(job, null);
    }
    cache.clear();
  }

  return { load, destroy };
}
