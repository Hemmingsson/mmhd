<script lang="ts">
  import { goto } from '$app/navigation';
  import { page } from '$app/state';
  import { isAdmin } from '#lib/auth/capabilities.ts';
  import { resolveDiscogsRelease } from '#lib/catalog/api.ts';
  import { listenReleaseBackTarget } from '#lib/catalog/listen-release-navigation.ts';
  import PageToolbarV2 from '#lib/components/v2/PageToolbarV2.svelte';
  import { Skeleton } from '#lib/components/ui/skeleton/index.ts';

  const discogsId = $derived(Number(page.params.discogsId));
  const listenContext = $derived(page.url.pathname.startsWith('/library/releases/discogs/'));
  const backTarget = $derived(
    listenContext
      ? listenReleaseBackTarget(page.url.searchParams.get('from'))
      : { label: 'Catalog', href: '/catalog' }
  );
  let error = $state<string | null>(null);

  $effect(() => {
    if (!Number.isFinite(discogsId) || discogsId < 1) {
      error = 'Invalid release id.';
      return;
    }
    if (listenContext && !isAdmin(page.data.user)) {
      error = 'Release browsing is only available to administrators.';
      return;
    }
    let cancelled = false;
    void (async () => {
      try {
        const { id } = await resolveDiscogsRelease(discogsId);
        if (cancelled) return;
        if (listenContext) {
          const query = new URLSearchParams({ source: 'discogs', sourceId: String(discogsId) });
          const from = page.url.searchParams.get('from');
          if (from) query.set('from', from);
          await goto(`/library/releases/${id}?${query}`, {
            replaceState: true,
            invalidateAll: true
          });
        } else {
          await goto(`/catalog/releases/${id}`, { replaceState: true, invalidateAll: true });
        }
      } catch {
        if (!cancelled) error = 'Could not open this release.';
      }
    })();
    return () => {
      cancelled = true;
    };
  });
</script>

<div class="bg-background-grouped flex min-h-0 flex-1 flex-col">
  <PageToolbarV2 title="Release" meta="Opening…" back={backTarget} grouped />
  <div class="mx-auto w-full max-w-3xl px-4 py-6 md:px-7">
    {#if error}
      <p class="text-destructive-text text-subheadline" role="alert">{error}</p>
    {:else}
      <Skeleton class="h-24 w-full rounded-xl" aria-busy="true" />
    {/if}
  </div>
</div>
