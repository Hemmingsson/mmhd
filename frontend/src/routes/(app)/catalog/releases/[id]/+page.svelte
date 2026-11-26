<script lang="ts">
  import { page } from '$app/state';
  import { ExternalLink } from '@lucide/svelte';
  import { acquireCatalogRelease, fetchCatalogRelease } from '#lib/catalog/api.ts';
  import CatalogAvailabilityPanel from '#lib/catalog/components/CatalogAvailabilityPanel.svelte';
  import CatalogCredits from '#lib/catalog/components/CatalogCredits.svelte';
  import CatalogImageGallery from '#lib/catalog/components/CatalogImageGallery.svelte';
  import CatalogOwnedBadge from '#lib/catalog/components/CatalogOwnedBadge.svelte';
  import CatalogTracklist from '#lib/catalog/components/CatalogTracklist.svelte';
  import { catalogRefHref } from '#lib/catalog/links.ts';
  import { catalogAcquireSummary, planCatalogTrackAcquire } from '#lib/catalog/catalog-release-acquire.ts';
  import { countCatalogTracks, formatCatalogFormats, catalogYearLabel } from '#lib/catalog/format.ts';
  import type { CatalogAcquireResultDto, CatalogReleaseDetailDto } from '#lib/catalog/types.ts';
  import { IsMobile } from '#lib/hooks/is-mobile.svelte.ts';
  import { LoaderCircle } from '@lucide/svelte';
  import { toast } from 'svelte-sonner';
  import { Button } from '#lib/components/ui/button/index.ts';
  import { ScrollArea } from '#lib/components/ui/scroll-area/index.ts';
  import { Skeleton } from '#lib/components/ui/skeleton/index.ts';
  import PageToolbarV2 from '#lib/components/v2/PageToolbarV2.svelte';
  import { motionFly } from '#lib/motion.ts';
  import { tabMemory } from '#lib/stores/tab-memory.svelte.ts';
  import { cubicOut } from 'svelte/easing';
  import { fly } from 'svelte/transition';

  const mobile = new IsMobile();
  const id = $derived(Number(page.params.id));
  let providerEditionId = $state<string | null>(null);
  let selectedTrackSequences = $state<Set<number>>(new Set());
  let trackAcquireBusy = $state(false);
  let trackAcquireResult = $state<CatalogAcquireResultDto | null>(null);

  function toggleTrack(sequence: number) {
    const next = new Set(selectedTrackSequences);
    if (next.has(sequence)) next.delete(sequence);
    else next.add(sequence);
    selectedTrackSequences = next;
  }

  async function acquireSelectedTracks(
    releaseId: number,
    tracklist: CatalogReleaseDetailDto['tracklist']
  ) {
    if (!providerEditionId) {
      toast.message('Pick a provider edition under Availability first');
      return;
    }
    const plan = planCatalogTrackAcquire(selectedTrackSequences, tracklist);
    if (plan.mode === 'abort') {
      toast.message(plan.message);
      return;
    }
    trackAcquireBusy = true;
    try {
      const result =
        plan.mode === 'per-track'
          ? await acquireCatalogRelease(releaseId, {
              providerEditionId,
              tracks: plan.tracks
            })
          : await acquireCatalogRelease(releaseId, { providerEditionId });
      trackAcquireResult = result;
      if (result.status === 'queued' || result.status === 'partial') {
        toast.success(catalogAcquireSummary(result));
        selectedTrackSequences = new Set();
      } else if (result.status === 'unavailable') {
        toast.message(result.message ?? 'Could not queue tracks');
      }
    } catch (e) {
      toast.error(e instanceof Error ? e.message : 'Acquire failed');
    } finally {
      trackAcquireBusy = false;
    }
  }
  const detailPromise = $derived(
    Number.isFinite(id) ? fetchCatalogRelease(id) : Promise.reject(new Error('Invalid release id'))
  );

  function remember(detail: CatalogReleaseDetailDto) {
    tabMemory.setTitle(page.url, detail.title);
    return detail;
  }
</script>

<div class="bg-background-grouped flex min-h-0 flex-1 flex-col">
  <ScrollArea class="min-h-0 flex-1">
    {#await detailPromise}
      <PageToolbarV2
        title="Release"
        meta="Loading…"
        back={{ label: 'Catalog', href: '/catalog?tab=releases' }}
        grouped
      />
      <div class="mx-auto flex w-full max-w-3xl flex-col gap-4 px-4 pb-10 md:px-7" aria-busy="true">
        <Skeleton class="aspect-square max-w-xs rounded-xl" />
        <Skeleton class="h-4 w-2/3" />
        <Skeleton class="h-24 w-full rounded-xl" />
      </div>
    {:then raw}
      {@const detail = remember(raw)}
      {@const trackCounts = countCatalogTracks(detail.tracklist)}
      {@const refreshFailed =
        !mobile.current && (detail.fetchState === 'Failed' || detail.fetchState === 'NotFound')}
      <PageToolbarV2
        title={detail.title}
        meta={[detail.artistDisplay, catalogYearLabel(detail.year), detail.country]
          .filter((x) => x && x !== '—')
          .join(' · ')}
        back={{ label: 'Catalog', href: '/catalog?tab=releases' }}
        grouped
      />
      <div class="mx-auto flex w-full max-w-3xl flex-col gap-8 px-4 pb-10 md:px-7">
        {#if refreshFailed}
          <p class="border-separator border-l-2 pl-3 text-sm">
            <strong>Refresh failed</strong>
            {#if detail.fetchedAtUtc}
              <br />Showing saved details · Last updated
              <time datetime={detail.fetchedAtUtc}>{new Date(detail.fetchedAtUtc).toLocaleString()}</time>
            {/if}
          </p>
        {/if}
          <header class="flex flex-col gap-4 sm:flex-row sm:items-start">
            <div class="min-w-0 flex-1 space-y-2">
              <div
                class="flex flex-wrap items-center gap-2"
                in:fly={motionFly({ y: 6, duration: 200, easing: cubicOut, opacity: 0 })}
              >
                {#if detail.ownership.ownedSongs > 0 || trackCounts.owned > 0}
                  <CatalogOwnedBadge owned />
                  {#if trackCounts.total > 0 && trackCounts.owned > 0 && trackCounts.owned < trackCounts.total}
                    <span
                      class="mh-crossfade text-muted-foreground text-footnote tabular-nums transition-opacity duration-200 ease-out md:text-xs"
                    >
                      Partial · <span class="text-foreground">{trackCounts.owned}</span> of
                      {trackCounts.total} tracks
                    </span>
                  {/if}
                {:else}
                  <span
                    class="text-muted-foreground-dim mh-crossfade text-footnote transition-opacity duration-200 ease-out md:text-xs"
                    >Catalog only</span
                  >
                {/if}
                {#if detail.master?.id != null}
                  <a
                    href="/catalog/masters/{detail.master.id}"
                    class="text-primary text-subheadline hover:underline md:text-sm">Master</a
                  >
                {/if}
                {#if detail.discogsUri}
                  <a
                    href={detail.discogsUri}
                    target="_blank"
                    rel="noopener noreferrer"
                    class="text-primary text-subheadline inline-flex items-center gap-1 hover:underline md:text-sm"
                  >
                    Discogs <ExternalLink class="size-3.5" aria-hidden="true" />
                  </a>
                {/if}
              </div>

              {#if detail.styles.length > 0}
                <div class="flex flex-wrap gap-2" aria-label="Styles">
                  {#each detail.styles as style (style)}
                    <a
                      href="/catalog?tab=releases&style={encodeURIComponent(style)}"
                      class="bg-secondary text-subheadline rounded-full px-3 py-1.5 md:text-sm"
                      >{style}</a
                    >
                  {/each}
                </div>
              {/if}

              {#if !mobile.current && detail.classifications?.length}
                <section>
                  <h2 class="font-semibold">Classifications</h2>
                  <ul>
                    {#each detail.classifications as term, i (i)}
                      <li>
                        {term.original} · {term.kind}{term.canonical &&
                        term.canonical !== term.original
                          ? ' · ' + term.canonical
                          : ''} · {term.source} ({term.field})
                      </li>
                    {/each}
                  </ul>
                </section>
              {/if}
              {#if detail.formats.length > 0}
                <p class="text-body md:text-sm">{formatCatalogFormats(detail.formats)}</p>
              {/if}

              {#if detail.labels.length > 0}
                <p class="text-body md:text-sm">
                  <span class="text-muted-foreground">Label</span>
                  {#each detail.labels as lab, i (lab.label.discogsId + ':' + i)}
                    {#if i > 0}<span>, </span>{/if}
                    {@const labelHref = catalogRefHref('label', lab.label)}
                    {#if labelHref}
                      <a href={labelHref} class="text-primary hover:underline">{lab.label.name}</a>
                    {:else}
                      {lab.label.name}
                    {/if}
                    {#if !mobile.current && lab.entityTypeName}
                      <span class="text-muted-foreground"> · {lab.entityTypeName}</span>
                    {/if}
                    {#if lab.catalogNumber}
                      <span class="text-muted-foreground"> — {lab.catalogNumber}</span>
                    {/if}
                  {/each}
                </p>
              {/if}

              {#if detail.released}
                <p class="text-muted-foreground text-footnote md:text-xs">
                  Released {detail.released}
                  {#if detail.status}
                    · {detail.status}
                  {/if}
                </p>
              {/if}
            </div>
          </header>

          <CatalogImageGallery images={detail.images} />

          <CatalogAvailabilityPanel
            releaseId={detail.id}
            discogsId={detail.discogsId}
            bind:providerEditionId
          />

          {#if detail.notes}
            <section aria-labelledby="release-notes">
              <h2 id="release-notes" class="text-title-2 mb-2 md:text-lg">Notes</h2>
              <p class="text-body whitespace-pre-wrap md:text-sm">{detail.notes}</p>
            </section>
          {/if}

          <section aria-labelledby="release-tracklist">
            <div class="mb-2 flex flex-wrap items-center justify-between gap-2">
              <div class="flex min-w-0 flex-wrap items-center gap-2">
                <h2 id="release-tracklist" class="text-title-2 md:text-lg">Tracklist</h2>
                {#if !mobile.current && selectedTrackSequences.size > 0}
                  <span
                    class="bg-primary/12 text-primary text-footnote rounded-full px-2.5 py-1 font-medium tabular-nums md:text-xs"
                    in:fly={motionFly({ y: 4, duration: 160, easing: cubicOut, opacity: 0 })}
                    out:fly={motionFly({ y: -4, duration: 120, easing: cubicOut, opacity: 0 })}
                  >
                    {selectedTrackSequences.size} selected
                  </span>
                {/if}
              </div>
              {#if !mobile.current}
                <Button
                  variant="tinted"
                  size="sm"
                  class="pointer-coarse:min-h-11 rounded-full gap-1.5"
                  disabled={trackAcquireBusy}
                  aria-busy={trackAcquireBusy}
                  onclick={() => void acquireSelectedTracks(detail.id, detail.tracklist)}
                >
                  {#if trackAcquireBusy}
                    <LoaderCircle
                      class="size-4 animate-spin motion-reduce:animate-none"
                      aria-hidden="true"
                    />
                  {/if}
                  {#key selectedTrackSequences.size > 0 ? 'some' : 'all'}
                    <span class="mh-crossfade transition-opacity duration-150 ease-out">
                      {#if selectedTrackSequences.size > 0}
                        Queue <span class="tabular-nums">{selectedTrackSequences.size}</span> selected
                      {:else}
                        Queue all tracks
                      {/if}
                    </span>
                  {/key}
                </Button>
              {/if}
            </div>
            {#if !mobile.current && trackAcquireResult?.tracks?.length}
              <ul
                class="text-muted-foreground text-footnote mb-3 flex flex-col gap-1 md:text-xs"
                aria-live="polite"
                in:fly={motionFly({ y: 8, duration: 200, easing: cubicOut, opacity: 0 })}
              >
                {#each trackAcquireResult.tracks as row (row.sequence + ':' + row.status)}
                  <li>
                    <span class="text-foreground">{row.title}</span>
                    · {row.status.replaceAll('-', ' ')}
                    {#if row.reason}
                      <span class="text-muted-foreground-dim"> — {row.reason}</span>
                    {/if}
                  </li>
                {/each}
              </ul>
            {/if}
            <CatalogTracklist
              tracks={detail.tracklist}
              selectable={!mobile.current}
              selectedSequences={selectedTrackSequences}
              onToggleTrack={toggleTrack}
            />
          </section>

          <CatalogCredits ordered={!mobile.current} credits={detail.artists} title="Artists" />
          <CatalogCredits ordered={!mobile.current} credits={detail.extraArtists} title="Credits" />

          {#if detail.companies.length > 0}
            <section>
              <h2 class="text-title-2 mb-2 md:text-lg">Companies</h2>
              <ul class="text-body flex flex-col gap-1 md:text-sm">
                {#each detail.companies as c, i (c.label.discogsId + ':' + i)}
                  <li>
                    {#if c.entityTypeName}
                      <span class="text-muted-foreground">{c.entityTypeName}: </span>
                    {/if}
                    {@const companyHref = catalogRefHref('label', c.label)}
                    {#if companyHref}
                      <a href={companyHref} class="text-primary hover:underline">{c.label.name}</a>
                    {:else}
                      {c.label.name}
                    {/if}
                    {#if !mobile.current && c.catalogNumber}
                      · {c.catalogNumber}{/if}
                  </li>
                {/each}
              </ul>
            </section>
          {/if}

          {#if detail.series.length > 0}
            <section>
              <h2 class="text-title-2 mb-2 md:text-lg">Series</h2>
              <ul class="text-body flex flex-col gap-1 md:text-sm">
                {#each detail.series as s, i (s.label.discogsId + ':' + i)}
                  <li>
                    {s.label.name}
                    {#if s.catalogNumber}
                      <span class="text-muted-foreground"> — {s.catalogNumber}</span>
                    {/if}
                  </li>
                {/each}
              </ul>
            </section>
          {/if}

          {#if detail.identifiers.length > 0}
            <section>
              <h2 class="text-title-2 mb-2 md:text-lg">Identifiers</h2>
              <ul class="text-body flex flex-col gap-1 md:text-sm">
                {#each detail.identifiers as ident, i (ident.type + ':' + ident.value + ':' + i)}
                  <li>
                    <span class="text-muted-foreground">{ident.type}:</span>
                    {ident.value}
                    {#if ident.description}
                      <span class="text-muted-foreground"> ({ident.description})</span>
                    {/if}
                  </li>
                {/each}
              </ul>
            </section>
          {/if}

          {#if detail.externalIds.length > 0}
            <section>
              <h2 class="text-title-2 mb-2 md:text-lg">External ids</h2>
              <ul class="text-body flex flex-col gap-1 md:text-sm">
                {#each detail.externalIds as ext (ext.provider + ':' + ext.externalId)}
                  <li>
                    <span class="text-muted-foreground">{ext.provider}:</span>
                    {ext.externalId}
                    <span class="text-muted-foreground text-footnote md:text-xs">
                      ({ext.source})</span
                    >
                  </li>
                {/each}
              </ul>
            </section>
          {/if}

          {#if detail.urls.length > 0}
            <section>
              <h2 class="text-title-2 mb-2 md:text-lg">Links</h2>
              <ul class="flex flex-col gap-1">
                {#each detail.urls as u (u.url)}
                  <li>
                    <a
                      href={u.url}
                      target="_blank"
                      rel="noopener noreferrer"
                      class="text-primary text-subheadline inline-flex items-center gap-1 hover:underline md:text-sm"
                    >
                      {u.kind || u.url}
                      <ExternalLink class="size-3.5" aria-hidden="true" />
                    </a>
                  </li>
                {/each}
              </ul>
            </section>
          {/if}
      </div>
    {:catch err}
      <PageToolbarV2
        title="Release"
        back={{ label: 'Catalog', href: '/catalog?tab=releases' }}
        grouped
      />
      <div class="mx-auto flex w-full max-w-3xl flex-col gap-3 px-4 py-10 md:px-7" role="alert">
        <p class="text-destructive-text text-subheadline md:text-sm">
          {err instanceof Error ? err.message : 'Failed to load release'}
        </p>
        <Button variant="gray" class="w-fit rounded-full" href="/catalog?tab=releases"
          >Back to catalog</Button
        >
      </div>
    {/await}
  </ScrollArea>
</div>
