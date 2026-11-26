import { flushSync, mount, unmount } from 'svelte';
import { describe, expect, it, vi } from 'vitest';
import Harness from '#lib/testing/VirtualWindowHarness.svelte';

async function settle() {
  flushSync();
  await new Promise((resolve) => setTimeout(resolve, 50));
  flushSync();
}
function setup(horizontal: boolean) {
  const viewport = document.createElement('div');
  viewport.dataset.scrollAreaViewport = '';
  Object.defineProperties(viewport, { clientHeight: { value: 400 }, clientWidth: { value: 400 } });
  viewport.getBoundingClientRect = () => new DOMRect(0, 0, 400, 400);
  vi.spyOn(HTMLElement.prototype, 'getBoundingClientRect').mockImplementation(
    function mockGeometry1(this: HTMLElement) {
      const offset = Number(
        this.closest<HTMLElement>('[data-fixture-offset]')?.dataset.fixtureOffset ?? 0
      );
      return new DOMRect(
        horizontal ? offset - viewport.scrollLeft : 0,
        horizontal ? 0 : offset - viewport.scrollTop,
        400,
        100
      );
    }
  );
  vi.spyOn(HTMLElement.prototype, 'offsetHeight', 'get').mockImplementation(function mockGeometry2(
    this: HTMLElement
  ) {
    return this === viewport ? 400 : this.hasAttribute('data-index') ? 100 : 0;
  });
  vi.spyOn(HTMLElement.prototype, 'offsetWidth', 'get').mockImplementation(function mockGeometry3(
    this: HTMLElement
  ) {
    return this === viewport ? 400 : 100;
  });
  document.body.append(viewport);
  return viewport;
}
for (const horizontal of [false, true]) {
  describe(horizontal ? 'horizontal window' : 'vertical window', () => {
    it('uses its own origin below preceding content and updates after layout changes', async () => {
      const viewport = setup(horizontal);
      const component = mount(Harness, { target: viewport, props: { horizontal } });
      const scroll = (position: number) => {
        if (horizontal) viewport.scrollLeft = position;
        else viewport.scrollTop = position;
        viewport.dispatchEvent(new Event('scroll'));
      };
      await settle();
      scroll(70000);
      await settle();
      const second = viewport.querySelectorAll<HTMLElement>('section')[1];
      expect(second.querySelector('[data-virtual-item="0"]')).not.toBeNull();
      expect(second.querySelectorAll('[data-virtual-item]').length).toBeLessThan(20);
      second.dataset.fixtureOffset = '73000';
      window.dispatchEvent(new Event('resize'));
      scroll(73000);
      await settle();
      expect(second.querySelector('[data-virtual-item="0"]')).not.toBeNull();
      await unmount(component);
    });
    it('continues reverse Tab at the last control of the preceding unmounted item', async () => {
      const viewport = setup(horizontal);
      const component = mount(Harness, { target: viewport, props: { horizontal } });
      await settle();
      if (horizontal) viewport.scrollLeft = 4000;
      else viewport.scrollTop = 4000;
      viewport.dispatchEvent(new Event('scroll'));
      await settle();
      const first = viewport
        .querySelector('section')!
        .querySelector<HTMLElement>('[data-virtual-item]')!;
      const index = Number(first.dataset.virtualItem);
      expect(index).toBeGreaterThan(0);
      const link = first.querySelector('a')!;
      link.focus();
      link.dispatchEvent(
        new KeyboardEvent('keydown', {
          key: 'Tab',
          shiftKey: true,
          bubbles: true,
          cancelable: true
        })
      );
      await settle();
      expect(document.activeElement?.textContent).toBe(`Last ${index - 1}`);
      await unmount(component);
    });
    if (!horizontal) {
      it('returns a shrunken list to its own origin from a deep position', async () => {
        const viewport = setup(false);
        const component = mount(Harness, { target: viewport });
        await settle();
        viewport.scrollTop = 32_000;
        viewport.dispatchEvent(new Event('scroll'));
        await settle();

        viewport.querySelector('button')!.click();
        await settle();

        expect(
          viewport.querySelectorAll<HTMLElement>('[data-virtual-count]')[0]?.dataset.virtualCount
        ).toBe('10');
        expect(viewport.scrollTop).toBe(2_000);
        await unmount(component);
        vi.restoreAllMocks();
      });

      it('does not move the shared viewport when a different list is in view', async () => {
        const viewport = setup(false);
        const component = mount(Harness, { target: viewport });
        await settle();
        viewport.scrollTop = 72_000;
        viewport.dispatchEvent(new Event('scroll'));
        await settle();

        viewport.querySelector('button')!.click();
        await settle();

        expect(viewport.scrollTop).toBe(72_000);
        await unmount(component);
        vi.restoreAllMocks();
      });
    }
  });
}
