import { describe, expect, it } from 'vitest';
import {
  catalogAcquireSummary,
  planCatalogTrackAcquire,
  type CatalogTracklistItem
} from './catalog-release-acquire.ts';

function item(overrides: Partial<CatalogTracklistItem> & Pick<CatalogTracklistItem, 'sequence'>): CatalogTracklistItem {
  return {
    position: String(overrides.sequence),
    title: `Row ${overrides.sequence}`,
    type: 'track',
    owned: false,
    subTracks: [],
    ...overrides
  };
}

describe('catalogAcquireSummary', () => {
  it('prefers counts over a bare zero-queued success', () => {
    expect(
      catalogAcquireSummary({
        status: 'partial',
        queued: 0,
        providerEditionId: '1',
        message: null,
        purchaseLinks: [],
        alreadyQueued: 7
      })
    ).toBe('7 already queued');
  });
});

describe('planCatalogTrackAcquire', () => {
  it('uses legacy path when nothing is selected', () => {
    const tracklist = [item({ sequence: 1 })];
    expect(planCatalogTrackAcquire(new Set(), tracklist)).toEqual({ mode: 'legacy' });
  });

  it('aborts when only non-audio rows are selected', () => {
    const tracklist = [
      item({ sequence: 1, type: 'index' }),
      item({ sequence: 2, type: 'track' })
    ];
    const plan = planCatalogTrackAcquire(new Set([1]), tracklist);
    expect(plan.mode).toBe('abort');
  });

  it('posts per-track payload when audio rows are selected', () => {
    const tracklist = [item({ sequence: 2, position: '2' })];
    const plan = planCatalogTrackAcquire(new Set([2]), tracklist);
    expect(plan).toEqual({
      mode: 'per-track',
      tracks: [{ sequence: 2, position: '2' }]
    });
  });
});