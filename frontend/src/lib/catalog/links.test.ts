import { describe, expect, it } from 'vitest';
import type { ProfileLink } from '#lib/library/library-profile.ts';
import {
  catalogDiscogsEntityHref,
  catalogRefHref,
  classificationBrowseHref,
  discogsBracketEntityHref,
  profileLinkInAppHref
} from './links.ts';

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

describe('catalog entity href builders', () => {
  it('never returns discogs.com for graph edges', () => {
    const hrefs = [
      catalogRefHref('label', { id: 3, discogsId: 99 }),
      catalogRefHref('label', { id: null, discogsId: 827 }),
      catalogRefHref('artist', { id: 5, discogsId: 1 }),
      catalogRefHref('artist', { id: null, discogsId: 42 }),
      catalogDiscogsEntityHref('label', 827),
      profileLinkInAppHref({ name: 'Ghostly', url: 'https://www.discogs.com/label/827' }),
      discogsBracketEntityHref('l', '123'),
      discogsBracketEntityHref('a', undefined, 'Aphex Twin')
    ];
    for (const href of hrefs) {
      expect(href).toBeTruthy();
      expect(href).not.toMatch(/discogs\.com/i);
    }
  });

  it('uses Listen details for named graph rows and catalog IDs only when names are absent', () => {
    expect(catalogRefHref('label', { id: 12, discogsId: 827, name: 'Warp' })).toBe(
      '/labels?name=Warp'
    );
    expect(catalogRefHref('artist', { id: 7, discogsId: 42, name: 'Aphex Twin' })).toBe(
      '/library?artist=Aphex%20Twin'
    );
    expect(catalogRefHref('label', { id: 12, discogsId: 827 })).toBe('/catalog/labels/12');
    expect(catalogRefHref('artist', { id: 7, discogsId: 42 })).toBe('/catalog/artists/7');
  });

  it('routes unresolved entities through in-app discogs open paths', () => {
    expect(catalogRefHref('label', { id: null, discogsId: 827 })).toBe(
      '/catalog/discogs/labels/827'
    );
    expect(catalogRefHref('artist', { id: null, discogsId: 42 })).toBe(
      '/catalog/discogs/artists/42'
    );
    expect(catalogDiscogsEntityHref('release', 2748670)).toBe('/catalog/discogs/releases/2748670');
  });

  it('uses Listen detail routes when a credit has only an entity name', () => {
    expect(catalogRefHref('label', { id: null, discogsId: null, name: 'Studio Barnhus' })).toBe(
      '/labels?name=Studio%20Barnhus'
    );
    expect(catalogRefHref('artist', { id: null, discogsId: null, name: 'Abdulla Rashim' })).toBe(
      '/library?artist=Abdulla%20Rashim'
    );
  });

  it('shapes library profile links from discogs urls', () => {
    const parent: ProfileLink = {
      name: 'EMI',
      url: 'https://www.discogs.com/label/1000'
    };
    expect(profileLinkInAppHref(parent)).toBe('/catalog/discogs/labels/1000');
    expect(
      profileLinkInAppHref(
        { name: 'Warp', url: 'https://www.discogs.com/label/3' },
        { catalogId: 9, entity: 'label' }
      )
    ).toBe('/labels?name=Warp');
  });

  it('maps bracket references to in-app routes', () => {
    expect(discogsBracketEntityHref('l', '123')).toBe('/catalog/discogs/labels/123');
    expect(discogsBracketEntityHref('a', '99')).toBe('/catalog/discogs/artists/99');
    expect(discogsBracketEntityHref('r', '42')).toBe('/catalog/discogs/releases/42');
    expect(discogsBracketEntityHref('a', undefined, 'Example Artist')).toBe(
      '/catalog?tab=artists&q=Example%20Artist'
    );
  });
});

describe('Listen entity links', () => {
  it('opens known and unknown artists and labels in their Listen detail routes', () => {
    expect(
      profileLinkInAppHref({ name: 'Artist B', url: 'https://example.com' }, { entity: 'artist' })
    ).toBe('/library?artist=Artist%20B');
    expect(
      profileLinkInAppHref({ name: 'Label X', url: 'https://example.com' }, { entity: 'label' })
    ).toBe('/labels?name=Label%20X');
  });
});
