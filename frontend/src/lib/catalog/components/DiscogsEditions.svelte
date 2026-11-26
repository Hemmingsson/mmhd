<script lang="ts">
  import { page as appPage } from '$app/state';
  import { SvelteMap, SvelteSet } from 'svelte/reactivity';
  import { onMount, untrack } from 'svelte';
  import { discogsEditions, queueDiscogsReleases } from '#lib/catalog/api.ts';
  import { Download, LoaderCircle, Check } from '@lucide/svelte';
  import { toast } from 'svelte-sonner';
  import { acquireSummary } from '#lib/artist-discography.ts';
  import * as AlertDialog from '#lib/components/ui/alert-dialog/index.ts';

  import CatalogReleaseCard from '#lib/catalog/components/CatalogReleaseCard.svelte';
  import CatalogArtistNameLink from './CatalogArtistNameLink.svelte';
  import { compareDiscogsEditions } from '#lib/catalog/discogs-edition-sort.ts';
  import { discogsDiscographyItemHref } from '#lib/catalog/discogs-discography-href.ts';
  import type { CatalogDiscographyItemDto as LabelEdition } from '#lib/catalog/types.ts';
  import { Button } from '#lib/components/ui/button/index.ts';
  import { motionFly } from '#lib/motion.ts';
  import { cn } from '#lib/utils.ts';
  import { cubicOut } from 'svelte/easing';
  import { fly } from 'svelte/transition';
  let {
    id,
    kind = 'label',
    cached = [],
    listenContext = false
  }: {
    id: number;
    kind?: 'artist' | 'label';
    cached?: LabelEdition[];
    listenContext?: boolean;
  } = $props();
  let entries = $state<LabelEdition[]>(untrack(() => cached));
  let page = 1;
  let pages = $state(1);
  let total = $state<number | null>(null);
  let busy = $state(true);
  let error = $state(false);
  const controller = new AbortController();
  let sort = $state('newest');
  let confirmAll = $state(false);
  const pending = new SvelteSet<number>();
  const finished = new SvelteSet<number>();
  let limit = $state(50);
  const ordered = $derived(entries.toSorted((a, b) => compareDiscogsEditions(a, b, sort)));
  const remaining = $derived(
    ordered.filter((row) => edition(row) && !finished.has(edition(row)!) && !row.owned)
  );
  async function load() {
    busy = true;
    error = false;
    try {
      while (page <= pages) {
        const data = await discogsEditions(id, page, controller.signal, kind);
        if (controller.signal.aborted) return;
        const merged = new SvelteMap((page === 1 ? [] : entries).map((e) => [key(e), e]));
        for (const item of data.items) merged.set(key(item), item);
        entries = [...merged.values()];
        total = data.pagination.items;
        pages = data.pagination.pages;
        page++;
      }
    } catch {
      if (!controller.signal.aborted) error = true;
    } finally {
      busy = false;
    }
  }
  onMount(() => {
    void load();
    return () => controller.abort();
  });
  function key(row: LabelEdition) {
    return [row.kind, row.discogsId, row.role].join('/');
  }
  function edition(row: LabelEdition) {
    return row.kind === 'master' ? row.editionDiscogsId : row.discogsId;
  }
  async function queue(rows: LabelEdition[]) {
    if (!rows.length || pending.size) return;
    const ids = rows.map((row) => edition(row)!);
    for (const id of ids) pending.add(id);
    const title = rows.length === 1 ? rows[0].title : `${rows.length} releases`;
    try {
      const result = await queueDiscogsReleases(ids);
      for (const item of result.results) {
        if (!item.error && !item.capped && (item.queued || item.alreadyOwned || item.alreadyQueued))
          finished.add(Number(item.key));
      }
      const detail = result.results.length === 1 ? result.results[0].error : null;
      if (detail && !result.queued) toast.error(title, { description: detail });
      else if (result.queued) toast.success(title, { description: acquireSummary(result) });
      else toast(title, { description: acquireSummary(result) });
    } catch (e) {
      toast.error(title, {
        description: e instanceof Error ? e.message : 'Could not queue this request.'
      });
    } finally {
      pending.clear();
    }
  }
</script>

<section class="my-6" aria-label="Discogs releases">
  <header class="flex flex-wrap items-center justify-between gap-x-3 gap-y-2">
    <h2 class="text-title-2 font-bold md:text-lg">
      Discogs releases{#if total !== null}<span
          class="text-muted-foreground font-normal tabular-nums"
        >
          · {total}</span
        >{/if}
    </h2>
    {#if remaining.length > 1}
      <div
        class="ml-auto"
        in:fly={motionFly({ y: 4, duration: 180, easing: cubicOut, opacity: 0 })}
      >
        <Button
          variant="tinted"
          size="sm"
          class="rounded-full pointer-coarse:min-h-11"
          disabled={busy || error || pending.size > 0}
          aria-busy={pending.size > 0}
          onclick={() => (confirmAll = true)}
        >
          <Download class="size-4" aria-hidden="true" />
          Get all missing
        </Button>
      </div>
    {/if}
    <label class="text-muted-foreground text-footnote flex items-center gap-2 md:text-xs">
      <span>Sort</span>
      <select
        class="bg-secondary text-foreground min-h-11 rounded-lg border border-transparent px-2 py-1.5 text-base md:min-h-0 md:text-sm"
        bind:value={sort}
      >
        <option value="newest">Newest first (owned first)</option>
        <option value="oldest">Oldest first (owned first)</option>
        <option value="title">Title A–Z (owned first)</option>
      </select>
    </label>
  </header>
  {#if busy}
    <p class="text-muted-foreground text-footnote py-2 md:text-xs" role="status">
      Loading releases{#if total}<span class="tabular-nums">
          · {entries.length} of {total}</span
        >{:else}…{/if}
    </p>
  {/if}
  {#if error}
    <p class="text-destructive-text text-subheadline py-2 md:text-sm" role="alert">
      Couldn’t load the complete Discogs list.
    </p>
    <Button
      variant="gray"
      size="sm"
      class="rounded-full pointer-coarse:min-h-11"
      disabled={busy}
      onclick={() => void load()}
    >
      Retry loading Discogs releases
    </Button>
  {/if}
  {#each ordered.slice(0, limit) as row (key(row))}
    <div
      class={cn(
        'border-separator flex items-center justify-between gap-3 border-b py-2',
        row.owned && 'border-l-primary border-l-2 pl-2'
      )}
    >
      <div class="min-w-0 flex-1">
        <CatalogReleaseCard
          item={row}
          href={discogsDiscographyItemHref(
            row,
            listenContext
              ? { context: 'listen', returnTo: `${appPage.url.pathname}${appPage.url.search}` }
              : undefined
          )}
          class="min-w-0"
        />
        {#if kind === 'label' && row.artistDisplay}
          <p class="text-muted-foreground text-footnote -mt-1 px-2 pb-2 md:text-xs">
            Artist · <CatalogArtistNameLink name={row.artistDisplay} />
          </p>
        {/if}
      </div>
      <Button
        variant="default"
        size="icon"
        class="size-11 shrink-0 rounded-full"
        aria-label={row.owned
          ? 'Owned in library'
          : finished.has(edition(row)!)
            ? 'Already handled'
            : `Get ${row.title}`}
        aria-busy={edition(row) != null && pending.has(edition(row)!)}
        disabled={!edition(row) || pending.size > 0 || finished.has(edition(row)!) || row.owned}
        onclick={() => void queue([row])}
      >
        {#if pending.has(edition(row)!)}
          <LoaderCircle class="size-5 animate-spin motion-reduce:animate-none" aria-hidden="true" />
        {:else if finished.has(edition(row)!) || row.owned}
          <Check class="size-5" aria-hidden="true" />
        {:else}
          <Download class="size-5" aria-hidden="true" />
        {/if}
      </Button>
    </div>
  {/each}
  {#if !busy && !error && !entries.length}
    <p class="text-muted-foreground text-body py-4 md:text-sm">
      Discogs lists no releases for this {kind}.
    </p>
  {/if}
  {#if entries.length > limit}
    <Button
      variant="ghost"
      size="sm"
      class="text-primary my-3 rounded-full pointer-coarse:min-h-11"
      onclick={() => (limit += 50)}
    >
      Show more releases
    </Button>
  {/if}
</section>

<AlertDialog.Root bind:open={confirmAll}>
  <AlertDialog.Content
    ><AlertDialog.Header
      ><AlertDialog.Title>Get missing tracks from {remaining.length} releases?</AlertDialog.Title>
      <AlertDialog.Description
        >Queue a download search for missing tracks. Tracks that no provider finds are marked Not
        found. Tracks already owned or on the way are skipped. The server’s request limit applies.</AlertDialog.Description
      ></AlertDialog.Header
    >
    <AlertDialog.Footer
      ><AlertDialog.Cancel>Cancel</AlertDialog.Cancel><AlertDialog.Action
        onclick={() => void queue(remaining)}>Get all missing</AlertDialog.Action
      ></AlertDialog.Footer
    ></AlertDialog.Content
  >
</AlertDialog.Root>
