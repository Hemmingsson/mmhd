import { describe, expect, it } from 'vitest';
import { render } from 'svelte/server';
import CatalogJointArtistSections from './CatalogJointArtistSections.svelte';

describe('Listen artist provider sections', () => {
  it('renders both independent provider sections for an artist without a confirmed profile', () => {
    const { body } = render(CatalogJointArtistSections, {
      props: { artistName: 'Abdulla Rashim' }
    });
    expect(body).toContain('data-testid="joint-section-spotify"');
    expect(body).toContain('data-testid="joint-section-deezer"');
    expect(body).not.toContain('Open in catalog');
    expect(body).not.toContain('>Get<');
  });
});
