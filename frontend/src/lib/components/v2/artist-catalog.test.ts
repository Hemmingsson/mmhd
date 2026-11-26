import { describe, expect, it, vi } from 'vitest';
import { render } from 'svelte/server';
import ArtistCatalog from './ArtistCatalogV2.svelte';
import { ArtistPageState } from '#lib/stores/artist-page.svelte.ts';

vi.mock('$app/state', () => ({ page: { url: new URL('http://localhost/') } }));

// A pending profile used to hide even the ready discography and its error/Retry state.
describe('artist catalog', () => {
  it('renders the discography while the independent profile request is pending', () => {
    const state = new ArtistPageState();
    state.artist = 'Abel';
    state.error = 'Discography unavailable';
    const { body } = render(ArtistCatalog, {
      props: { profile: new Promise<null>(() => {}), state, hrefFor: () => null, compact: false }
    });
    expect(body).toContain('Discography unavailable');
    expect(body).toContain('Retry');
    expect(body).not.toContain('Open in catalog');
    expect(body).not.toContain('>Get<');
  });
});
