<script lang="ts" generics="T">
  import { tick, untrack } from 'svelte';
  import type { Snippet } from 'svelte';
  import { createVirtualizer } from '@tanstack/svelte-virtual';
  import { observeListOffset } from '#lib/virtual-list-offset.ts';

  let {
    items,
    columns = 1,
    estimateSize,
    gap = 0,
    class: className = '',
    rowClass = '',
    keyFor,
    children
  }: {
    items: readonly T[];
    columns?: number;
    estimateSize: number;
    gap?: number;
    class?: string;
    rowClass?: string;
    keyFor: (item: T) => string;
    children: Snippet<[item: T, index: number]>;
  } = $props();

  let list = $state<HTMLElement | null>(null);
  let previousItems: readonly T[];
  let focusRequest = 0;
  let scrollMargin = $state(0);

  function findScrollElement(): HTMLElement | null {
    if (typeof document === 'undefined') return null;
    for (
      let parent = list?.parentElement;
      parent && parent !== document.body;
      parent = parent.parentElement
    ) {
      if (parent.hasAttribute('data-scroll-area-viewport')) return parent;
      const { overflowY } = getComputedStyle(parent);
      if (overflowY === 'auto' || overflowY === 'scroll' || overflowY === 'overlay') return parent;
    }
    return (document.scrollingElement as HTMLElement | null) ?? null;
  }

  const virtualizer = createVirtualizer<HTMLElement, HTMLElement>({
    count: 0,
    getScrollElement: findScrollElement,
    estimateSize: () => estimateSize,
    overscan: 4,
    getItemKey: (row) => keyFor(items[row * columns]) ?? row
  });

  const virtualizerOptions = $derived.by(() => {
    const rowCount = Math.ceil(items.length / columns);
    const rowSize = estimateSize;
    const rowGap = gap;
    const currentColumns = columns;
    const currentItems = items;
    const currentKey = keyFor;
    return {
      count: rowCount,
      scrollMargin,
      estimateSize: () => rowSize,
      gap: rowGap,
      overscan: 4,
      getItemKey: (row: number) => currentKey(currentItems[row * currentColumns]) ?? row
    };
  });

  $effect(() => {
    const options = virtualizerOptions;
    const currentItems = items;
    const resetScroll = previousItems !== undefined && currentItems !== previousItems;
    previousItems = currentItems;
    untrack(() => {
      const scrollElement = resetScroll ? findScrollElement() : null;
      // Decide against the previous extent before a filter replaces the row count.
      const wasInsideList =
        scrollElement !== null &&
        scrollElement.scrollTop >= scrollMargin &&
        scrollElement.scrollTop < scrollMargin + $virtualizer.getTotalSize();
      $virtualizer.setOptions(options);
      if (scrollElement && wasInsideList) scrollElement.scrollTop = scrollMargin;
    });
  });

  const attachList = (element: HTMLElement) => {
    list = element;
    const scroller = untrack(findScrollElement);
    const stop = untrack(() =>
      scroller
        ? observeListOffset(element, scroller, false, (offset) => {
            scrollMargin = offset;
          })
        : () => {}
    );
    return () => {
      stop();
      if (list === element) list = null;
    };
  };
  const measureRow = (element: HTMLElement) => {
    $virtualizer.measureElement(element);
  };

  function rowItems(row: number): T[] {
    return items.slice(row * columns, (row + 1) * columns);
  }

  async function keepTabbingInWindow(event: KeyboardEvent) {
    if (event.key !== 'Tab' || !list?.contains(event.target as Node)) return;
    const focusables = [
      ...list.querySelectorAll<HTMLElement>(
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
    const rowIndex = Math.floor(nextIndex / columns);
    $virtualizer.scrollToIndex(rowIndex, { align: 'auto' });
    await tick();
    if (!list.querySelector(`[data-virtual-item="${nextIndex}"]`)) {
      const scrollElement = findScrollElement();
      if (scrollElement) {
        const listOffset =
          list.getBoundingClientRect().top -
          scrollElement.getBoundingClientRect().top +
          scrollElement.scrollTop;
        scrollElement.scrollTop = listOffset + rowIndex * (estimateSize + gap);
        scrollElement.dispatchEvent(new Event('scroll'));
      }
    }
    await tick();
    await new Promise<void>((resolve) => requestAnimationFrame(() => resolve()));
    await tick();
    if (request !== focusRequest) return;
    const target = list?.querySelector(`[data-virtual-item="${nextIndex}"]`);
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
  {@attach attachList}
  role="list"
  class={className}
  data-virtual-count={items.length}
  style="height: {$virtualizer.getTotalSize()}px; position: relative; width: 100%;"
>
  {#each $virtualizer.getVirtualItems() as row (row.key)}
    <div
      data-index={row.index}
      role="presentation"
      {@attach measureRow}
      class={rowClass}
      style="position: absolute; top: 0; left: 0; width: 100%; transform: translateY({row.start -
        scrollMargin}px);"
    >
      {#each rowItems(row.index) as item, column (keyFor(item))}
        {@const itemIndex = row.index * columns + column}
        <div
          data-virtual-item={itemIndex}
          role="listitem"
          aria-setsize={items.length}
          aria-posinset={itemIndex + 1}
          style="display: contents;"
        >
          {@render children(item, itemIndex)}
        </div>
      {/each}
    </div>
  {/each}
</div>
