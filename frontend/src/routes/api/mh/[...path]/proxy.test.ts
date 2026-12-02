import { afterEach, expect, test, vi } from 'vitest';
import { GET, POST } from './+server';

function call(path: string, controller: AbortController, method = 'GET') {
  const url = new URL('http://localhost/api/mh/' + path);
  const request = new Request(url, { method, signal: controller.signal });
  return (method === 'POST' ? POST : GET)({
    request,
    params: { path },
    url,
    locals: {}
  } as Parameters<typeof GET>[0]);
}

afterEach(() => {
  vi.useRealTimers();
  vi.unstubAllGlobals();
});

test('keeps the release header budget for a connected caller', async () => {
  vi.useFakeTimers();
  let signal!: AbortSignal;
  vi.stubGlobal('fetch', (_url: string, init: RequestInit) => {
    signal = init.signal!;
    return new Promise<Response>((_, reject) => {
      signal.addEventListener('abort', () => reject(new Error('aborted')));
    });
  });
  const pending = call('api/catalog/releases/1', new AbortController());
  await vi.advanceTimersByTimeAsync(239_999);
  expect(signal.aborted).toBe(false);
  await vi.advanceTimersByTimeAsync(1);
  expect((await pending).status).toBe(504);
});

test.each([
  ['GET', 'api/catalog/releases/1', true],
  ['POST', 'api/catalog/discogs/releases/queue', false],
  ['GET', 'api/enrichment/progress', false]
])('handles disconnect after headers for %s %s', async (method, path, cancel) => {
  vi.useFakeTimers();
  let signal!: AbortSignal;
  vi.stubGlobal('fetch', (_url: string, init: RequestInit) => {
    signal = init.signal!;
    return Promise.resolve(new Response('body'));
  });
  const caller = new AbortController();
  const response = await call(path, caller, method);
  await vi.advanceTimersByTimeAsync(240_000);
  expect(signal.aborted).toBe(false);
  caller.abort();
  expect(signal.aborted).toBe(cancel);
  expect(response.status).toBe(200);
});
