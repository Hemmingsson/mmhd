<script lang="ts">
  let { url, lookup, source }: { url?: string | null; lookup?: string; source: string } = $props();
  let resolved = $state<string | null>(null);
  $effect(() => {
    resolved = null;
    if (url || !lookup) return;
    const controller = new AbortController();
    void fetch(lookup, { signal: controller.signal })
      .then(async (response) => {
        if (!response.ok) return;
        const data = (await response.json()) as { coverUrl?: string };
        if (!controller.signal.aborted) resolved = data.coverUrl ?? null;
      })
      .catch(() => {});
    return () => controller.abort();
  });
  const cover = $derived(url || resolved);
</script>

{#key cover}
  {#if cover}
    <img
      src={cover}
      alt={source + ' cover'}
      class="size-14 min-w-14 rounded object-contain"
      referrerpolicy="no-referrer"
      onerror={(e) => e.currentTarget.setAttribute('hidden', '')}
    />
    <span class="text-muted-foreground whitespace-nowrap [img:not([hidden])+&]:hidden"
      >No cover</span
    >
  {:else}
    <span class="text-muted-foreground whitespace-nowrap">No cover</span>
  {/if}
{/key}
