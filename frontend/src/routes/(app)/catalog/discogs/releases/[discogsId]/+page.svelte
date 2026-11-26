<script lang="ts">
  import { goto } from '$app/navigation';
  import { page } from '$app/state';
  import { resolveDiscogsRelease } from '#lib/catalog/api.ts';
  import PageToolbarV2 from '#lib/components/v2/PageToolbarV2.svelte';
  import { Skeleton } from '#lib/components/ui/skeleton/index.ts';

  const discogsId = $derived(Number(page.params.discogsId));
  let error = $state<string | null>(null);

  $effect(() => {
    if (!Number.isFinite(discogsId) || discogsId < 1) {
      error = 'Invalid release id.';
      return;
    }
    let cancelled = false;
    void (async () => {
      try {
        const { id } = await resolveDiscogsRelease(discogsId);
        if (!cancelled)
          await goto(`/catalog/releases/${id}`, { replaceState: true, invalidateAll: true });
      } catch {
        if (!cancelled) error = 'Could not open this release in the catalog.';
      }
    })();
    return () => {
      cancelled = true;
    };
  });
</script>

<div class="bg-background-grouped flex min-h-0 flex-1 flex-col">
  <PageToolbarV2
    title="Release"
    meta="Opening…"
    back={{ label: 'Catalog', href: '/catalog' }}
    grouped
  />
  <div class="mx-auto w-full max-w-3xl px-4 py-6 md:px-7">
    {#if error}
      <p class="text-destructive-text text-subheadline" role="alert">{error}</p>
    {:else}
      <Skeleton class="h-24 w-full rounded-xl" aria-busy="true" />
    {/if}
  </div>
</div>
