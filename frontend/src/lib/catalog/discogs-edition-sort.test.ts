import { describe, expect, it } from 'vitest';
import { compareDiscogsEditions } from './discogs-edition-sort.ts';
import type { CatalogDiscographyItemDto } from './types.ts';

const row = (
  partial: Partial<CatalogDiscographyItemDto> &
    Pick<CatalogDiscographyItemDto, 'discogsId' | 'title'>
): CatalogDiscographyItemDto => ({
  kind: 'release',
  masterId: null,
  releaseId: partial.discogsId,
  artistDisplay: null,
  year: null,
  role: null,
  format: null,
  label: null,
  catalogNumber: null,
  thumbnailUrl: null,
  owned: false,
  ...partial
});

describe('compareDiscogsEditions', () => {
  it('sorts owned editions before catalog-only at the same year', () => {
    const owned = row({ discogsId: 1, title: 'A', year: 2000, owned: true });
    const catalog = row({ discogsId: 2, title: 'B', year: 2000, owned: false });
    expect(compareDiscogsEditions(owned, catalog, 'newest')).toBeLessThan(0);
    expect(compareDiscogsEditions(catalog, owned, 'newest')).toBeGreaterThan(0);
  });

  it('keeps newest-year order among owned rows', () => {
    const newer = row({ discogsId: 1, title: 'A', year: 2010, owned: true });
    const older = row({ discogsId: 2, title: 'B', year: 2000, owned: true });
    expect([newer, older].toSorted((a, b) => compareDiscogsEditions(a, b, 'newest'))).toEqual([
      newer,
      older
    ]);
  });

  it('tie-breaks on discogsId after title', () => {
    const a = row({ discogsId: 1, title: 'Same', owned: false });
    const b = row({ discogsId: 2, title: 'Same', owned: false });
    expect(compareDiscogsEditions(a, b, 'title')).toBeLessThan(0);
  });
});
