import { describe, expect, it } from 'vitest';
import { render } from 'svelte/server';
import CatalogJointReleaseRow from './CatalogJointReleaseRow.svelte';
import type { CatalogJointReleaseDto } from '#lib/catalog/types.ts';
import CatalogJointArtistSections from './CatalogJointArtistSections.svelte';

describe('Listen artist provider sections', () => {
  it('renders both independent provider sections for an artist without a confirmed profile', () => {
    const { body } = render(CatalogJointArtistSections, {
      props: { artistName: 'Abdulla Rashim' }
    });
    expect(body).toContain('data-testid="joint-section-spotify"');
    expect(body).toContain('data-testid="joint-section-deezer"');
    expect(body).not.toContain('Open in catalog');
  });
});

const release: CatalogJointReleaseDto = {
  key: 'album:123',
  title: 'Family Vacation',
  kind: 'album',
  year: 2013,
  coverUrl: null,
  owned: false,
  editionIds: ['123']
};

describe('loaded joint release actions', () => {
  it.each(['spotify', 'deezer'] as const)(
    'keeps %s releases readable without acquisition permission',
    (source) => {
      const { body } = render(CatalogJointReleaseRow, {
        props: { release, source, canAcquire: false, onget: () => {} }
      });
      expect(body).toContain('Family Vacation');
      expect(body).not.toContain('aria-label="Get ');
    }
  );

  it('offers an explicit Get for an admin viewing an unowned release', () => {
    const { body } = render(CatalogJointReleaseRow, {
      props: { release, source: 'spotify', canAcquire: true, onget: () => {} }
    });
    expect(body).toContain('aria-label="Get Family Vacation from Spotify"');
  });

  it('does not offer Get for an owned release', () => {
    const { body } = render(CatalogJointReleaseRow, {
      props: {
        release: { ...release, owned: true },
        source: 'spotify',
        canAcquire: true,
        onget: () => {}
      }
    });
    expect(body).not.toContain('aria-label="Get ');
  });
});
