<script lang="ts" generics="T">
  import type { Snippet } from 'svelte';
  import { tick, untrack } from 'svelte';
  import { createVirtualizer } from '@tanstack/svelte-virtual';
  import { observeListOffset } from '#lib/virtual-list-offset.ts';

  let {
    items,
    estimateSize,
    gap = 0,
    keyFor,
    children
  }: {
    items: readonly T[];
    estimateSize: number;
    gap?: number;
    keyFor: (item: T) => string;
    children: Snippet<[item: T, index: number]>;
  } = $props();

  let host = $state<HTMLElement | null>(null);
  let focusRequest = 0;
  let scrollMargin = $state(0);
  function findScrollElement(): HTMLElement | null {
    if (typeof document === 'undefined') return null;
    for (
      let node = host?.parentElement;
      node && node !== document.body;
      node = node.parentElement
    ) {
      if (node.hasAttribute('data-scroll-area-viewport')) return node;
      const { overflowX } = getComputedStyle(node);
      if (overflowX === 'auto' || overflowX === 'scroll' || overflowX === 'overlay') return node;
    }
    return null;
  }

  const virtualizer = createVirtualizer<HTMLElement, HTMLElement>({
    count: 0,
    horizontal: true,
    getScrollElement: findScrollElement,
    estimateSize: () => estimateSize,
    gap: 0,
    overscan: 3,
    getItemKey: (index) => keyFor(items[index]) ?? index
  });

  const options = $derived({
    count: items.length,
    scrollMargin,
    horizontal: true,
    estimateSize: () => estimateSize,
    gap,
    overscan: 3,
    getItemKey: (index: number) => keyFor(items[index]) ?? index
  });

  $effect(() => {
    const current = options;
    untrack(() => $virtualizer.setOptions(current));
  });

  function attachHost(element: HTMLElement) {
    host = element;
    const scroller = untrack(findScrollElement);
    const stop = untrack(() =>
      scroller
        ? observeListOffset(element, scroller, true, (offset) => {
            scrollMargin = offset;
          })
        : () => {}
    );
    return () => {
      stop();
      if (host === element) host = null;
    };
  }

  async function keepTabbingInWindow(event: KeyboardEvent) {
    if (event.key !== 'Tab' || !host?.contains(event.target as Node)) return;
    const focusables = [
      ...host.querySelectorAll<HTMLElement>(
        'a[href], button:not([disabled]), input:not([disabled]), select:not([disabled]), textarea:not([disabled]), [tabindex]:not([tabindex="-1"])'
      )
    ];
    const current = focusables.indexOf(event.target as HTMLElement);
    const atWindowEdge = event.shiftKey ? current === 0 : current === focusables.length - 1;
    if (!atWindowEdge) return;

    const item = (event.target as HTMLElement).closest<HTMLElement>('[data-virtual-item]');
    const currentIndex = Number(item?.dataset.virtualItem);
    if (!Number.isInteger(currentIndex)) return;
    const nextIndex = currentIndex + (event.shiftKey ? -1 : 1);
    if (nextIndex < 0 || nextIndex >= items.length) return;

    event.preventDefault();
    const request = ++focusRequest;
    $virtualizer.scrollToIndex(nextIndex, { align: 'auto' });
    await tick();
    if (!host.querySelector(`[data-virtual-item="${nextIndex}"]`)) {
      const scrollElement = findScrollElement();
      if (scrollElement) {
        const listOffset =
          host.getBoundingClientRect().left -
          scrollElement.getBoundingClientRect().left +
          scrollElement.scrollLeft;
        scrollElement.scrollLeft = listOffset + nextIndex * (estimateSize + gap);
        scrollElement.dispatchEvent(new Event('scroll'));
      }
    }
    await tick();
    await new Promise<void>((resolve) => requestAnimationFrame(() => resolve()));
    await tick();
    if (request !== focusRequest) return;
    const target = host?.querySelector(`[data-virtual-item="${nextIndex}"]`);
    const controls = target
      ? [
          ...target.querySelectorAll<HTMLElement>(
            'a[href], button:not([disabled]), input:not([disabled]), select:not([disabled]), textarea:not([disabled]), [tabindex]:not([tabindex="-1"])'
          )
        ].filter((element) => element.tabIndex >= 0 && !element.closest('[hidden], [inert]'))
      : [];
    (event.shiftKey ? controls.at(-1) : controls[0])?.focus();
  }
</script>

<svelte:window onkeydown={keepTabbingInWindow} />
<div
  {@attach attachHost}
  role="list"
  style="height: 260px; position: relative; width: {$virtualizer.getTotalSize()}px;"
>
  {#each $virtualizer.getVirtualItems() as item (item.key)}
    <div
      data-index={item.index}
      role="presentation"
      style="position: absolute; top: 0; left: 0; height: 260px; transform: translateX({item.start -
        scrollMargin}px); width: {estimateSize}px;"
    >
      <div
        data-virtual-item={item.index}
        role="listitem"
        aria-setsize={items.length}
        aria-posinset={item.index + 1}
        style="display: contents;"
      >
        {@render children(items[item.index], item.index)}
      </div>
    </div>
  {/each}
</div>
