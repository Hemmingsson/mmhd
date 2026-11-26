<script lang="ts">
  import { toast } from 'svelte-sonner';
  import { acquireArtistReleases } from '#lib/api-client.ts';
  import {
    fetchJointArtistSection,
    fetchLibraryArtistId,
    queueSpotifyAlbum
  } from '#lib/catalog/api.ts';
  import {
    JOINT_SOURCE_LABEL,
    JOINT_SOURCES,
    isSectionVisible,
    jointSectionNote,
    loadJointSection,
    loadJointSections,
    summarizeJointAcquire,
    type JointSectionState
  } from '#lib/catalog/joint-sections.ts';
  import type {
    CatalogJointReleaseDto,
    CatalogJointSectionDto,
    CatalogJointSource
  } from '#lib/catalog/types.ts';
  import CatalogOwnedBadge from '#lib/catalog/components/CatalogOwnedBadge.svelte';
  import { Button } from '#lib/components/ui/button/index.ts';
  import { Skeleton } from '#lib/components/ui/skeleton/index.ts';

  type Props = {
    /** Local catalog artist id, when known, so the backend can use stored external ids and Discogs discography for homonym disambiguation. */
    artistId?: number | null;
    /** The artist being viewed; the sources are matched to this name, not to a library row. */
    artistName: string;
  };
  const { artistId, artistName }: Props = $props();

  /** A catalog lists hundreds of releases for a prolific artist; build the first rows, then the rest on request. */
  const INITIAL_ROWS = 24;

  let states = $state<JointSectionState[]>(
    JOINT_SOURCES.map((source) => ({ source, state: 'loading' }))
  );
  let expanded = $state<Record<string, boolean>>({});
  let busy = $state<Record<string, boolean>>({});
  let queued = $state<Record<string, boolean>>({});
  let loadToken = 0;
  let resolvedArtistId: number | undefined;

  async function loadArtistSections(
    idSource: number | null | undefined,
    name: string,
    token: number
  ) {
    if (!name.trim()) return;
    let id: number | null | undefined;
    try {
      id = idSource === undefined ? await fetchLibraryArtistId(name) : idSource;
    } catch {
      id = null;
    }
    if (token !== loadToken) return;
    resolvedArtistId = id != null && id > 0 ? id : undefined;
    await loadJointSections(
      name,
      (source, artist) => fetchJointArtistSection(source, artist, resolvedArtistId),
      (section) => {
        if (token !== loadToken) return;
        states = states.map((s) =>
          s.source === section.source ? { source: s.source, state: 'loaded', section } : s
        );
      }
    );
  }

  $effect(() => {
    const idSource = artistId;
    const name = artistName;
    const token = ++loadToken;
    states = JOINT_SOURCES.map((source) => ({ source, state: 'loading' }));
    expanded = {};
    busy = {};
    queued = {};
    resolvedArtistId = undefined;
    void loadArtistSections(idSource, name, token);
    return () => {
      loadToken++;
    };
  });

  const visible = $derived(states.filter(isSectionVisible));

  function releaseKey(section: CatalogJointSectionDto, release: CatalogJointReleaseDto) {
    return `${section.source}:${release.key}`;
  }

  async function retry(source: CatalogJointSource) {
    const id = resolvedArtistId;
    const name = artistName;
    const token = loadToken;
    states = states.map((s) => (s.source === source ? { source, state: 'loading' } : s));
    const section = await loadJointSection(source, name, (s, artist) =>
      fetchJointArtistSection(s, artist, id)
    );
    if (token !== loadToken || name !== artistName || id !== resolvedArtistId) return;
    states = states.map((s) => (s.source === source ? { source, state: 'loaded', section } : s));
  }

  async function get(section: CatalogJointSectionDto, release: CatalogJointReleaseDto) {
    const key = releaseKey(section, release);
    const id = resolvedArtistId;
    const name = artistName;
    const token = loadToken;
    busy[key] = true;
    try {
      const outcome =
        section.source === 'deezer'
          ? summarizeJointAcquire({
              source: 'deezer',
              data: await acquireArtistReleases(name, [
                { key: release.key, editionIds: release.editionIds, kind: release.kind }
              ])
            })
          : summarizeJointAcquire({
              source: 'spotify',
              data: await queueSpotifyAlbum(name, release.editionIds, release.kind)
            });
      if (token !== loadToken || name !== artistName || id !== resolvedArtistId) return;
      if (outcome.done) queued[key] = true;
      if (outcome.tone === 'error') toast.error(outcome.message);
      else if (outcome.tone === 'success') toast.success(outcome.message);
      else toast(outcome.message);
    } catch (err) {
      if (token !== loadToken || name !== artistName || id !== resolvedArtistId) return;
      toast.error(err instanceof Error ? err.message : 'Could not queue this release.');
    } finally {
      if (token === loadToken && name === artistName && id === resolvedArtistId) {
        busy[key] = false;
      }
    }
  }
</script>

{#each visible as state (state.source)}
  <section aria-labelledby="joint-{state.source}" data-testid="joint-section-{state.source}">
    <h2 id="joint-{state.source}" class="text-title-2 mb-2 md:text-lg">
      {JOINT_SOURCE_LABEL[state.source]}
    </h2>
    {#if state.state === 'loading'}
      <div
        role="status"
        aria-busy="true"
        aria-label="Loading {JOINT_SOURCE_LABEL[state.source]} releases"
        class="flex flex-col gap-2"
      >
        <Skeleton class="h-14 w-full rounded-xl" />
        <Skeleton class="h-14 w-full rounded-xl" />
      </div>
    {:else}
      {@const section = state.section}
      {@const note = jointSectionNote(section)}
      {#if section.matchedName}
        <p class="text-muted-foreground text-footnote mb-2 md:text-xs">
          Matched as {section.matchedName}
        </p>
      {/if}
      {#if note}
        <div class="flex flex-wrap items-center gap-3">
          <p
            class="text-muted-foreground text-subheadline md:text-sm"
            role={section.status === 'failed' ? 'alert' : undefined}
          >
            {note}
          </p>
          {#if section.status === 'failed'}
            <Button
              variant="gray"
              size="sm"
              class="rounded-full"
              aria-label="Retry {JOINT_SOURCE_LABEL[section.source]}"
              onclick={() => void retry(section.source)}
            >
              Retry
            </Button>
          {/if}
        </div>
      {/if}
      {#if section.releases.length > 0}
        {@const shown = expanded[section.source]
          ? section.releases
          : section.releases.slice(0, INITIAL_ROWS)}
        <ul class="flex flex-col">
          {#each shown as release (release.key)}
            {@const key = releaseKey(section, release)}
            {@const isQueued = Boolean(queued[key])}
            <li class="flex items-center gap-3 rounded-xl p-2">
              <div
                class="bg-muted size-14 shrink-0 overflow-hidden rounded-md md:size-16"
                aria-hidden="true"
              >
                {#if release.coverUrl}
                  <img
                    src={release.coverUrl}
                    alt=""
                    loading="lazy"
                    class="size-full object-cover"
                  />
                {/if}
              </div>
              <div class="min-w-0 flex-1">
                <p class="text-body truncate md:text-sm">{release.title}</p>
                <p class="text-muted-foreground text-footnote truncate md:text-xs">
                  {[release.year, release.kind].filter(Boolean).join(' · ')}
                </p>
                <CatalogOwnedBadge owned={release.owned} compact />
              </div>
              {#if !release.owned}
                <Button
                  variant="gray"
                  class="shrink-0 rounded-full"
                  disabled={busy[key] || isQueued || release.editionIds.length === 0}
                  onclick={() => void get(section, release)}
                  aria-label="{isQueued
                    ? 'Queued'
                    : 'Get'} {release.title} from {JOINT_SOURCE_LABEL[section.source]}"
                >
                  {isQueued ? 'Queued' : 'Get'}
                </Button>
              {/if}
            </li>
          {/each}
        </ul>
        {#if section.releases.length > INITIAL_ROWS && !expanded[section.source]}
          <Button
            variant="gray"
            class="mt-2 w-fit rounded-full"
            aria-expanded={Boolean(expanded[section.source])}
            aria-label="Show all {section.releases.length} {JOINT_SOURCE_LABEL[
              section.source
            ]} releases"
            onclick={() => (expanded[section.source] = true)}
          >
            Show all {section.releases.length}
          </Button>
        {/if}
      {/if}
    {/if}
  </section>
{/each}
