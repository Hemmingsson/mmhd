import { describe, expect, it } from 'vitest';
import { readFileSync } from 'node:fs';
import { render } from 'svelte/server';
import ArtistActions from './ArtistActionsV2.svelte';
import { ArtistPageState } from '#lib/stores/artist-page.svelte.ts';

describe('artist actions', () => {
  it('does not wire an Open in catalog detour into the Listen artist hero', () => {
    const source = readFileSync(new URL('./ArtistActionsV2.svelte', import.meta.url), 'utf8');
    expect(source).not.toContain('OpenInCatalogLink');
    expect(source).not.toContain('Open in catalog');
  });

  it('keeps the remaining artist actions renderable without library playback', () => {
    const page = new ArtistPageState();
    page.artist = 'Axel Boman';
    const { body } = render(ArtistActions, {
      props: { page, canPlay: false, onplay: () => {}, onshuffle: () => {} }
    });
    expect(body).not.toContain('Open in catalog');
  });
});
