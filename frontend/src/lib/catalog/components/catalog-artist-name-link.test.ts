import { describe, expect, it } from 'vitest';
import { render } from 'svelte/server';
import CatalogArtistNameLink from './CatalogArtistNameLink.svelte';

describe('artist names on a Listen label page', () => {
  it('opens an unowned name in the Listen artist detail route', () => {
    const { body } = render(CatalogArtistNameLink, { props: { name: 'Artist B' } });

    expect(body).toContain('href="/library?artist=Artist%20B"');
    expect(body).toContain('Artist B');
    expect(body).not.toContain('/catalog?');
  });
});
