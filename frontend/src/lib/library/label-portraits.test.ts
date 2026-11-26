import { describe, expect, it, vi } from 'vitest';
import { createLabelPortraitLoader, type LabelPortraitPage } from './label-portraits.ts';

function page(names: string[], total = names.length): LabelPortraitPage {
  return {
    items: names.map((name, index) => ({
      id: index + 1,
      discogsId: index + 1,
      name,
      fetchState: 'Fetched',
      thumbnailUrl: `/api/catalog/images/${index + 1}`,
      releaseCount: 1
    })),
    total,
    page: 1,
    pageSize: 200
  };
}

describe('label portrait lookups', () => {
  it('uses a portrait only when the bounded catalog query proves a unique exact identity', async () => {
    const fetchPage = vi
      .fn()
      .mockResolvedValueOnce(page(['A Label']))
      .mockResolvedValueOnce(page(['Duplicate', 'Duplicate']))
      .mockResolvedValueOnce(page(['A Label'], 201));
    const loader = createLabelPortraitLoader(fetchPage);

    const first = loader.load('A Label');
    const duplicateRequest = loader.load('a label');
    await expect(first.promise).resolves.toBe('/api/mh/api/catalog/images/1');
    await expect(duplicateRequest.promise).resolves.toBe('/api/mh/api/catalog/images/1');
    const ambiguous = loader.load('Duplicate');
    const tooMany = loader.load('Too many results');
    await expect(ambiguous.promise).resolves.toBeNull();
    await expect(tooMany.promise).resolves.toBeNull();
    expect(fetchPage).toHaveBeenCalledTimes(3);
    first.release();
    duplicateRequest.release();
    ambiguous.release();
    tooMany.release();
    loader.destroy();
  });

  it('aborts and clears route-scoped pending lookups when destroyed', async () => {
    let signal: AbortSignal | undefined;
    const fetchPage = vi.fn((_query, currentSignal: AbortSignal) => {
      signal = currentSignal;
      return new Promise<LabelPortraitPage>(() => {});
    });
    const loader = createLabelPortraitLoader(fetchPage);
    const result = loader.load('A Label');
    loader.destroy();
    await expect(result.promise).resolves.toBeNull();
    expect(signal?.aborted).toBe(true);
  });

  it('drops queued lookups when virtual tiles release their demand', async () => {
    const pending: ((value: LabelPortraitPage) => void)[] = [];
    const fetchPage = vi.fn(
      () => new Promise<LabelPortraitPage>((resolve) => pending.push(resolve))
    );
    const loader = createLabelPortraitLoader(fetchPage);
    const requests = Array.from({ length: 50 }, (_, index) => loader.load(`Label ${index}`));
    expect(fetchPage).toHaveBeenCalledTimes(4);

    for (const request of requests.slice(4)) request.release();
    pending[0]!(page(['Label 0']));
    await Promise.resolve();
    await Promise.resolve();
    expect(fetchPage).toHaveBeenCalledTimes(4);

    for (const request of requests.slice(0, 4)) request.release();
    loader.destroy();
    await Promise.all(requests.map((request) => request.promise));
  });
});
