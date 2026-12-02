import { describe, expect, it, vi } from 'vitest';
import { render } from 'svelte/server';
import ArtistGrid from './LibraryArtistsGridV2.svelte';

const viewport = vi.hoisted(() => ({ compact: false }));
vi.mock('#lib/hooks/is-mobile.svelte.ts', () => ({
  IsMobile: class {
    get current() {
      return viewport.compact;
    }
  }
}));

const groups = Array.from({ length: 1457 }, (_, i) => ({
  key: `artist-${i}`,
  label: `${i < 700 ? 'A' : 'Z'} Artist ${i}`,
  trackCount: 10,
  albumCount: 2,
  coverArtist: `Artist ${i}`,
  coverTitle: 'Album',
  coverUrl: `/cover/${i}`
}));

describe('large artist list first render', () => {
  it.each([false, true])(
    'builds only the first screen of artwork, retaining every searchable link (compact=%s)',
    (compact) => {
      viewport.compact = compact;
      const { body } = render(ArtistGrid, {
        props: { groups, hrefFor: (group) => `/library?artist=${group.key}`, portrait: () => null }
      });
      expect(body.match(/<a\s/g)).toHaveLength(groups.length);
      for (const group of groups) {
        expect(body).toContain(`href="/library?artist=${group.key}"`);
        expect(body).toContain(`>${group.label}<`);
      }
      expect(body.match(/<img\s/g)).toHaveLength(36);
      if (compact) {
        expect(body).toContain('id="artists-letter-Z"');
        expect(body).toContain('aria-label="Jump to Z"');
      }
    }
  );
});
