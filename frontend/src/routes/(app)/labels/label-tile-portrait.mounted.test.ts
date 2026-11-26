import { flushSync, mount, unmount } from 'svelte';
import { describe, expect, it } from 'vitest';
import LabelTilePortrait from './LabelTilePortrait.svelte';

describe('mounted label tile portrait', () => {
  it('keeps the initials mounted until a resolved portrait arrives and releases its request', async () => {
    let resolvePortrait!: (url: string | null) => void;
    let released = false;
    const target = document.createElement('div');
    document.body.append(target);
    const component = mount(LabelTilePortrait, {
      target,
      props: {
        name: 'Example Label',
        loadPortrait: () => ({
          promise: new Promise<string | null>((resolve) => (resolvePortrait = resolve)),
          release: () => (released = true)
        })
      }
    });
    await new Promise((resolve) => setTimeout(resolve, 0));

    const art = target.querySelector<HTMLElement>('.art')!;
    expect(art.textContent).toContain('E');
    expect(target.querySelector('img')).toBeNull();

    resolvePortrait('/synthetic/label.svg');
    await Promise.resolve();
    flushSync();
    const image = target.querySelector<HTMLImageElement>('img')!;
    expect(image.src).toContain('/synthetic/label.svg');
    expect(image.getAttribute('width')).toBe('160');
    expect(image.getAttribute('height')).toBe('160');

    await unmount(component);
    expect(released).toBe(true);
    target.remove();
  });
});
