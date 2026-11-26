<script lang="ts">
  import VirtualizedRows from '#lib/components/v2/VirtualizedRows.svelte';
  import VirtualizedHorizontal from '#lib/components/v2/VirtualizedHorizontal.svelte';
  let { horizontal = false }: { horizontal?: boolean } = $props();
  const items = Array.from({ length: 500 }, (_, i) => String(i));
</script>

{#each [2000, 70000] as offset (offset)}
  <section data-fixture-offset={offset}>
    {#if horizontal}
      <VirtualizedHorizontal {items} estimateSize={100} keyFor={(item) => item}>
        {#snippet children(item)}
          <a href={'#' + item}>First {item}</a><button>Last {item}</button>
        {/snippet}
      </VirtualizedHorizontal>
    {:else}
      <VirtualizedRows {items} estimateSize={100} keyFor={(item) => item}>
        {#snippet children(item)}
          <a href={'#' + item}>First {item}</a><button>Last {item}</button>
        {/snippet}
      </VirtualizedRows>
    {/if}
  </section>
{/each}
