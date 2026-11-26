<script lang="ts">
  import type { EnrichmentCandidate } from '#lib/api-client.ts';
  import type { ReviewCandidate } from '#lib/review-helpers.ts';
  import ReviewCover from './ReviewCover.svelte';
  import { Spinner } from '#lib/components/ui/spinner/index.js';

  let {
    candidates,
    embedded,
    embeddedCover,
    pickedKey,
    loading,
    onpickEmbedded,
    onpick
  }: {
    candidates: ReviewCandidate[];
    embeddedCover: string;
    embedded?: EnrichmentCandidate | null;
    pickedKey: string | null;
    loading?: boolean;
    onpickEmbedded: () => void;
    onpick: (candidate: ReviewCandidate) => void;
  } = $props();

  const group = $props.id();
  const fields = [
    ['title', 'Title'],
    ['artist', 'Artist'],
    ['album', 'Album'],
    ['year', 'Year'],
    ['label', 'Record label'],
    ['catalogNumber', 'Catalog number']
  ] as const;
  const visibleFields = $derived(
    fields.filter(([key]) => embedded?.[key] || candidates.some((c) => c.fields[key]))
  );

  const differences = $derived(
    new Set(
      fields
        .filter(([key]) => candidates.some((c) => c.fields[key] !== candidates[0].fields[key]))
        .map(([key]) => key)
    )
  );
</script>

{#if candidates.length || embedded}
  <div
    role="region"
    aria-label="Candidate comparison"
    class="max-w-full overflow-x-auto overflow-y-hidden rounded-lg border"
  >
    <table class="w-full border-collapse text-left text-sm">
      <caption class="sr-only">Compare provider candidates and select the tags to apply</caption>
      <thead class="bg-muted text-muted-foreground">
        <tr>
          <th scope="col" class="bg-muted sticky left-0">Source</th>
          <th scope="col">Cover</th>
          {#each visibleFields as [key, title] (key)}
            <th
              scope="col"
              class={['artist', 'title', 'album'].includes(key) ? 'min-w-36' : 'whitespace-nowrap'}
              >{title}</th
            >
          {/each}
          <th scope="col">Confidence</th>
        </tr>
      </thead>
      <tbody>
        {#if embedded}
          <tr>
            <th scope="row" class="bg-background sticky left-0">
              <label class="flex min-h-11 cursor-pointer items-center gap-2 whitespace-nowrap">
                <input
                  type="radio"
                  name={group}
                  checked={pickedKey === 'embedded'}
                  onchange={onpickEmbedded}
                />
                Embedded
              </label>
            </th>
            <td><ReviewCover url={embeddedCover} source="Embedded" /></td>
            {#each visibleFields as [key] (key)}
              <td class={{ nowrap: key === 'year' }}>{embedded[key] || '—'}</td>
            {/each}
            <td>—</td>
          </tr>
        {/if}
        {#each candidates as c (c.key)}
          <tr>
            <th scope="row" class="bg-background sticky left-0">
              <label class="flex min-h-11 cursor-pointer items-center gap-2 whitespace-nowrap">
                <input
                  type="radio"
                  name={group}
                  checked={pickedKey === c.key}
                  onchange={() => onpick(c)}
                />
                {c.source}
              </label>
            </th>
            <td><ReviewCover url={c.coverUrl} lookup={c.coverLookup} source={c.source} /></td>
            {#each visibleFields as [key] (key)}
              <td
                class={{
                  nowrap: key === 'year',
                  'bg-accent font-medium': embedded
                    ? String(c.fields[key] ?? '') !== String(embedded[key] ?? '')
                    : differences.has(key)
                }}>{c.fields[key] || '—'}</td
              >
            {/each}
            <td class="nowrap">{c.score == null ? '—' : Math.round(c.score * 100) + '%'}</td>
          </tr>
        {/each}
      </tbody>
    </table>
  </div>
{/if}
{#if !candidates.length && loading}
  <div class="flex items-center gap-2 p-3"><Spinner class="size-4" /> Loading candidates…</div>
{:else if !candidates.length}
  <p class="text-muted-foreground p-3 text-sm">
    No fingerprint matches. Edit the tags below, or skip this file.
  </p>
{/if}

<style>
  th,
  td {
    padding: 0.5rem 0.75rem;
    vertical-align: middle;
  }
  th,
  .nowrap {
    white-space: nowrap;
  }
  td {
    overflow-wrap: break-word;
  }
  tbody tr {
    border-top: 1px solid var(--border);
  }
</style>
