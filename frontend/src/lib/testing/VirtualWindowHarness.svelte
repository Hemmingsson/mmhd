<script lang="ts">
  import VirtualizedRows from '#lib/components/v2/VirtualizedRows.svelte';
  import VirtualizedHorizontal from '#lib/components/v2/VirtualizedHorizontal.svelte';
  let { horizontal = false }: { horizontal?: boolean } = $props();
  const secondItems = Array.from({ length: 500 }, (_, i) => String(i));
  let firstItems = $state(secondItems);
</script>

{#each [2000, 70000] as offset (offset)}
  <section data-fixture-offset={offset}>
    {#if offset === 2000}
      <button type="button" onclick={() => (firstItems = firstItems.slice(0, 10))}
        >Shrink first list</button
      >
    {/if}
    {#if horizontal}
      <VirtualizedHorizontal
        items={offset === 2000 ? firstItems : secondItems}
        estimateSize={100}
        keyFor={(item) => item}
      >
        {#snippet children(item)}
          <a href={'#' + item}>First {item}</a><button>Last {item}</button>
        {/snippet}
      </VirtualizedHorizontal>
    {:else}
      <VirtualizedRows
        items={offset === 2000 ? firstItems : secondItems}
        estimateSize={100}
        keyFor={(item) => item}
      >
        {#snippet children(item)}
          <a href={'#' + item}>First {item}</a><button>Last {item}</button>
        {/snippet}
      </VirtualizedRows>
    {/if}
  </section>
{/each}
