import { describe, expect, it } from 'vitest';
import { classificationBrowseHref } from './links.ts';

describe('catalog links', () => {
  it('routes broad genres to the styles catalog', () => {
    expect(
      classificationBrowseHref({
        original: 'Electronic',
        source: 'Discogs',
        field: 'genres',
        kind: 'genre',
        canonical: 'Electronic',
        genreId: 1
      })
    ).toBe('/catalog?tab=styles&q=Electronic');
  });

  it('routes styles to the release style filter', () => {
    expect(
      classificationBrowseHref({
        original: 'Dub Techno',
        source: 'Discogs',
        field: 'styles',
        kind: 'style',
        canonical: 'Dub Techno',
        genreId: null
      })
    ).toBe('/catalog?tab=releases&style=Dub%20Techno');
  });
});