import { describe, expect, it, vi } from 'vitest';
import { fetchLibraryProfile } from './library-profile.ts';

describe('library profile requests', () => {
  it('aborts a slow artist profile request when its route signal is canceled', async () => {
    let receivedSignal: AbortSignal | null = null;
    vi.stubGlobal(
      'fetch',
      vi.fn((_input: RequestInfo | URL, init?: RequestInit) => {
        receivedSignal = init?.signal as AbortSignal;
        return new Promise<Response>((_resolve, reject) => {
          receivedSignal?.addEventListener(
            'abort',
            () => reject(new DOMException('The operation was aborted', 'AbortError')),
            { once: true }
          );
        });
      })
    );
    const route = new AbortController();
    const request = fetchLibraryProfile('artist', 'Slow synthetic artist', route.signal);

    expect(receivedSignal).toBe(route.signal);
    route.abort();

    await expect(request).rejects.toMatchObject({ name: 'AbortError' });
    expect(route.signal.aborted).toBe(true);
  });
});
