import { describe, expect, it } from 'vitest';
import type { CatalogDiscographyItemDto } from './types.ts';
import { discogsDiscographyItemHref } from './discogs-discography-href.ts';

function item(
  partial: Partial<CatalogDiscographyItemDto> &
    Pick<CatalogDiscographyItemDto, 'kind' | 'discogsId' | 'title'>
): CatalogDiscographyItemDto {
  return {
    masterId: null,
    releaseId: null,
    artistDisplay: null,
    year: null,
    role: null,
    format: null,
    label: null,
    catalogNumber: null,
    thumbnailUrl: null,
    owned: false,
    ...partial
  };
}

describe('discogsDiscographyItemHref', () => {
  it('never returns a discogs.com URL', () => {
    const samples = [
      item({ kind: 'release', discogsId: 1, title: 'A', releaseId: 10 }),
      item({ kind: 'release', discogsId: 2, title: 'B' }),
      item({ kind: 'master', discogsId: 3, title: 'C', masterId: 5 }),
      item({ kind: 'master', discogsId: 4, title: 'D', editionDiscogsId: 99 })
    ];
    for (const row of samples) {
      expect(discogsDiscographyItemHref(row)).not.toMatch(/discogs\.com/i);
    }
  });

  it('uses catalog ids when the graph already holds the row', () => {
    expect(
      discogsDiscographyItemHref(
        item({ kind: 'master', discogsId: 565, title: 'SAW', masterId: 12 })
      )
    ).toBe('/catalog/masters/12');
    expect(
      discogsDiscographyItemHref(
        item({ kind: 'release', discogsId: 2748670, title: 'SAW', releaseId: 34 })
      )
    ).toBe('/catalog/releases/34');
  });

  it('routes unresolved rows through in-app discogs open paths', () => {
    expect(
      discogsDiscographyItemHref(item({ kind: 'release', discogsId: 2748670, title: 'SAW' }))
    ).toBe('/catalog/discogs/releases/2748670');
    expect(
      discogsDiscographyItemHref(
        item({ kind: 'master', discogsId: 565, title: 'SAW', editionDiscogsId: 2748670 })
      )
    ).toBe('/catalog/discogs/masters/565');
  });

  it('keeps an unowned release in Listen and carries its Discogs identity and label back path', () => {
    expect(
      discogsDiscographyItemHref(
        item({ kind: 'release', discogsId: 38968949, title: 'Colombiance' }),
        { context: 'listen', returnTo: '/labels?name=Studio%20Barnhus' }
      )
    ).toBe(
      '/library/releases/discogs/38968949?source=discogs&sourceId=38968949&from=%2Flabels%3Fname%3DStudio%2520Barnhus'
    );
  });

  it('opens a resolved release in Listen while retaining provider identity', () => {
    expect(
      discogsDiscographyItemHref(
        item({ kind: 'release', discogsId: 38968949, releaseId: 81, title: 'Colombiance' }),
        { context: 'listen', returnTo: '/labels?name=Studio%20Barnhus' }
      )
    ).toBe(
      '/library/releases/81?source=discogs&sourceId=38968949&from=%2Flabels%3Fname%3DStudio%2520Barnhus'
    );
  });
});
