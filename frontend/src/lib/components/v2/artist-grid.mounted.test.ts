import { flushSync, mount, unmount } from 'svelte';
import { describe, expect, it, vi } from 'vitest';
import LibraryArtistsGridV2 from './LibraryArtistsGridV2.svelte';

function groups(count: number) {
  return Array.from({ length: count }, (_, index) => ({
    key: `artist-${index}`,
    label: `Artist ${String(index).padStart(5, '0')}`,
    trackCount: 2,
    albumCount: 1,
    coverArtist: `Artist ${index}`,
    coverTitle: `Album ${index}`,
    coverUrl: `/api/mh/songs/${index}/cover`
  }));
}

function scrollHost() {
  const viewport = document.createElement('div');
  viewport.dataset.scrollAreaViewport = '';
  viewport.style.overflowY = 'auto';
  Object.defineProperties(viewport, {
    clientHeight: { configurable: true, value: 640 },
    clientWidth: { configurable: true, value: 1200 }
  });
  viewport.getBoundingClientRect = () => new DOMRect(0, 0, 1200, 640);
  document.body.append(viewport);
  return viewport;
}

async function settle() {
  flushSync();
  await new Promise((resolve) => setTimeout(resolve, 20));
  flushSync();
}

describe('large artist grid', () => {
  it('keeps mounted cards and image sources bounded at the start and after deep scroll', async () => {
    const viewport = scrollHost();
    vi.spyOn(HTMLElement.prototype, 'getBoundingClientRect').mockImplementation(
      function mockGeometry1(this: HTMLElement) {
        return new DOMRect(
          0,
          -viewport.scrollTop,
          1200,
          this.hasAttribute('data-index') ? 220 : 640
        );
      }
    );
    const originalOffsetHeight = Object.getOwnPropertyDescriptor(
      HTMLElement.prototype,
      'offsetHeight'
    );
    Object.defineProperty(HTMLElement.prototype, 'offsetHeight', {
      configurable: true,
      get(this: HTMLElement) {
        if (this.hasAttribute('data-index')) return 220;
        if (this.hasAttribute('data-scroll-area-viewport')) return 640;
        return 0;
      }
    });
    const mountStartedAt = performance.now();
    const component = mount(LibraryArtistsGridV2, {
      target: viewport,
      props: {
        groups: groups(5000),
        hrefFor: (group: { label: string }) => `/library?artist=${encodeURIComponent(group.label)}`
      }
    });
    await settle();

    const firstCards = viewport.querySelectorAll('a[aria-label^="Browse Artist"]');
    const firstImages = viewport.querySelectorAll('img[src]');
    console.info(
      '[large-grid-fixture] initial',
      JSON.stringify({
        items: 5000,
        mountMs: Number((performance.now() - mountStartedAt).toFixed(1)),
        cards: firstCards.length,
        images: firstImages.length,
        mountedRows: viewport.querySelectorAll('[data-index]').length,
        virtualHeight: viewport.querySelector('[data-virtual-count]')?.getAttribute('style'),
        clientHeight: viewport.clientHeight
      })
    );
    expect(firstCards.length).toBeLessThanOrEqual(100);
    expect(firstImages.length).toBeLessThanOrEqual(100);

    const lastMountedCard = [
      ...viewport.querySelectorAll<HTMLAnchorElement>('a[aria-label^="Browse Artist"]')
    ].at(-1)!;
    const tabEvent = new KeyboardEvent('keydown', { key: 'Tab', bubbles: true, cancelable: true });
    lastMountedCard.dispatchEvent(tabEvent);
    await settle();
    expect(tabEvent.defaultPrevented).toBe(true);
    expect(
      viewport.querySelector('[data-virtual-item="35"]')?.contains(document.activeElement)
    ).toBe(true);

    viewport.scrollTop = 195_000;
    viewport.dispatchEvent(new Event('scroll'));
    await settle();

    const deepCards = viewport.querySelectorAll('a[aria-label^="Browse Artist"]');
    const deepImages = viewport.querySelectorAll('img[src]');
    console.info(
      '[large-grid-fixture] deep-scroll',
      JSON.stringify({ items: 5000, cards: deepCards.length, images: deepImages.length })
    );
    expect(deepCards.length).toBeLessThanOrEqual(100);
    expect(deepImages.length).toBeLessThanOrEqual(100);
    expect(viewport.textContent).toContain('Artist 04000');

    await unmount(component);
    if (originalOffsetHeight) {
      Object.defineProperty(HTMLElement.prototype, 'offsetHeight', originalOffsetHeight);
    } else {
      Reflect.deleteProperty(HTMLElement.prototype, 'offsetHeight');
    }
    vi.restoreAllMocks();
  });
});
