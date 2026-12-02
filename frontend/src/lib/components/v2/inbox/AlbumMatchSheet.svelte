<script lang="ts">
  import { onMount, untrack } from 'svelte';
  import * as BottomSheet from '#lib/components/ui/bottom-sheet/index.ts';
  import { Input } from '#lib/components/ui/input/index.ts';
  import { Button } from '#lib/components/ui/button/index.ts';
  import {
    approveReviewRelease,
    previewReviewRelease,
    searchReviewReleases,
    type AlbumReviewChoice,
    type AlbumReviewPreview
  } from '#lib/api-client.ts';

  let {
    album,
    artist,
    trackSearch,
    songIds,
    onclose,
    onapproved
  }: {
    album: string;
    artist: string;
    trackSearch: string;
    songIds: number[];
    onclose: () => void;
    onapproved: (ids: number[]) => void;
  } = $props();
  let q = $state(untrack(() => album));
  let source = $state<AlbumReviewChoice['source']>('apple');
  let choices = $state<AlbumReviewChoice[]>([]);
  let choice = $state<AlbumReviewChoice | null>(null);
  let preview = $state<AlbumReviewPreview | null>(null);
  let selected = $state<number[]>([]);
  let label = $state('');
  let catalogNumber = $state('');
  let touchedLabel = $state(false);
  let touchedNumber = $state(false);
  let busy = $state(false);
  let saving = $state(false);
  let error = $state('');
  const fileByTrack = $derived(
    new Map(preview?.files.filter((f) => f.trackIndex != null).map((f) => [f.trackIndex, f]))
  );
  const unresolved = $derived(preview?.files.filter((f) => f.trackIndex == null) ?? []);

  async function search(byTrack = false) {
    if (busy || !(byTrack ? trackSearch : q.trim())) return;
    busy = true;
    choices = [];
    error = '';
    try {
      choices = await searchReviewReleases(byTrack ? trackSearch : q.trim(), source, byTrack);
    } catch (e) {
      error = e instanceof Error ? e.message : 'Could not search releases.';
    } finally {
      busy = false;
    }
  }

  async function compare(hit: AlbumReviewChoice) {
    busy = true;
    error = '';
    try {
      const result = await previewReviewRelease(hit, songIds);
      choice = hit;
      preview = result;
      selected = result.files.filter((f) => f.trackIndex != null).map((f) => f.id);
      const matched = result.files.filter((f) => f.trackIndex != null);
      const first = matched[0];
      const samePair = matched.every(
        (f) => f.label === first?.label && f.catalogNumber === first?.catalogNumber
      );
      const existing =
        !result.release.label && !result.release.catalogNumber && samePair ? first : undefined;
      label = result.release.label ?? existing?.label ?? '';
      catalogNumber = result.release.catalogNumber ?? existing?.catalogNumber ?? '';
      touchedLabel = false;
      touchedNumber = false;
    } catch (e) {
      error = e instanceof Error ? e.message : 'Could not load this release.';
    } finally {
      busy = false;
    }
  }

  async function approve() {
    if (!preview || !choice || saving || !selected.length) return;
    saving = true;
    error = '';
    try {
      const result = await approveReviewRelease(choice, {
        songIds,
        approveIds: selected,
        version: preview.version,
        label: touchedLabel || preview.release.label != null ? label : undefined,
        catalogNumber:
          touchedNumber || preview.release.catalogNumber != null ? catalogNumber : undefined
      });
      onapproved(result.approved);
    } catch (e) {
      error = e instanceof Error ? e.message : 'Could not approve this album.';
    } finally {
      saving = false;
    }
  }
  onMount(() => {
    void search();
  });
</script>

<BottomSheet.Root
  open
  title="Match album"
  description={artist + ' · ' + album}
  onOpenChange={(open) => {
    if (!open && !saving) onclose();
  }}
  escapeKeydownBehavior={saving ? 'ignore' : 'close'}
  interactOutsideBehavior={saving ? 'ignore' : 'close'}
  bodyClass="space-y-4 px-4 pb-5"
>
  {#snippet leading()}
    <BottomSheet.Action onclick={onclose} disabled={saving}>Cancel</BottomSheet.Action>
  {/snippet}
  {#snippet trailing()}
    {#if preview}
      <BottomSheet.Action prominent disabled={saving || selected.length === 0} onclick={approve}>
        {saving ? 'Approving…' : 'Approve ' + selected.length}
      </BottomSheet.Action>
    {/if}
  {/snippet}
  {#if error}<p role="alert" class="text-destructive text-sm">{error}</p>{/if}
  {#if preview}
    <div>
      <h3 class="font-semibold">{preview.release.album}</h3>
      <p class="text-muted-foreground text-sm">
        {preview.release.artist}{preview.release.year ? ' · ' + preview.release.year : ''} · {choice?.source ===
        'apple'
          ? 'Apple Music'
          : 'Discogs'}
      </p>
      <Button
        variant="link"
        class="px-0"
        disabled={saving}
        onclick={() => {
          preview = null;
          error = '';
        }}>Choose another release</Button
      >
    </div>
    <div class="grid gap-3 sm:grid-cols-2">
      <label
        >Label<Input
          bind:value={label}
          maxlength={512}
          disabled={saving}
          oninput={() => (touchedLabel = true)}
          placeholder="Keep existing labels"
        /></label
      >
      <label
        >Catalog number<Input
          bind:value={catalogNumber}
          maxlength={256}
          disabled={saving}
          oninput={() => (touchedNumber = true)}
          placeholder="Keep existing numbers"
        /></label
      >
    </div>
    <ul class="divide-border divide-y">
      {#each preview.release.tracks as track, index (index)}
        {@const file = fileByTrack.get(index)}
        <li class="py-2">
          <label class="flex items-start gap-2">
            {#if file}<input
                type="checkbox"
                class="mt-1"
                value={file.id}
                bind:group={selected}
                disabled={saving}
              />{/if}
            <span class="min-w-0">
              <span class="font-medium"
                >{track.position ?? [track.disc, track.number].filter((n) => n != null).join('.')}
                {track.title}</span
              >
              <span class="text-muted-foreground block text-sm"
                >{track.artist ?? 'Unknown artist'}</span
              >
              <span class="block text-sm break-all">{file?.fileName ?? 'No matching file'}</span>
              {#if file?.label || file?.catalogNumber}
                <span class="text-muted-foreground block text-xs"
                  >{[file.label, file.catalogNumber].filter(Boolean).join(' · ')}</span
                >
              {/if}
            </span>
          </label>
        </li>
      {/each}
    </ul>
    {#if unresolved.length}
      <h3 class="font-semibold">Files left in review ({unresolved.length})</h3>
      <ul>
        {#each unresolved as file (file.id)}<li class="py-1 text-sm break-all">
            {file.fileName}
          </li>{/each}
      </ul>
    {/if}
  {:else}
    <form
      class="space-y-2"
      onsubmit={(e) => {
        e.preventDefault();
        void search();
      }}
    >
      <label class="block"
        >Release source
        <select
          class="bg-input block w-full rounded-md p-2"
          value={source}
          disabled={busy}
          onchange={(event) => {
            source = event.currentTarget.value === 'discogs' ? 'discogs' : 'apple';
            void search();
          }}
        >
          <option value="apple">Apple Music</option><option value="discogs"
            >Local Discogs catalog</option
          >
        </select>
      </label>
      <label class="block"
        >Album search<Input type="search" bind:value={q} maxlength={512} disabled={busy} /></label
      >
      <Button type="submit" disabled={busy || !q.trim()}>Search</Button>
      {#if trackSearch && source === 'apple'}
        <Button type="button" variant="outline" disabled={busy} onclick={() => void search(true)}
          >Find via {trackSearch}</Button
        >
      {/if}
    </form>
    {#if busy}<p role="status">Loading…</p>
    {:else if choices.length}
      <ul class="divide-border divide-y">
        {#each choices as hit (hit.id)}
          <li>
            <button
              type="button"
              class="hover:bg-input block w-full rounded-md p-2 text-start"
              onclick={() => void compare(hit)}
            >
              <span class="font-medium">{hit.title}</span>
              <span class="text-muted-foreground block text-sm"
                >{[hit.artist, hit.edition, '#' + hit.id].filter(Boolean).join(' · ')}</span
              >
            </button>
          </li>
        {/each}
      </ul>
    {:else if !error}<p>No releases found. Try another title or source.</p>{/if}
  {/if}
</BottomSheet.Root>
