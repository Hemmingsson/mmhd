<script lang="ts">
  import CatalogOwnedBadge from './CatalogOwnedBadge.svelte';
  import { creditDisplayName } from '#lib/catalog/credits.ts';
  import { catalogTrackDuration } from '#lib/catalog/format.ts';
  import type { CatalogTrackDto } from '#lib/catalog/types.ts';
  import { cn } from '#lib/utils.ts';

  type Props = {
    tracks: CatalogTrackDto[];
    selectable?: boolean;
    selectedSequences?: ReadonlySet<number>;
    onToggleTrack?: (sequence: number) => void;
    class?: string;
  };
  const {
    tracks,
    selectable = false,
    selectedSequences,
    onToggleTrack,
    class: className
  }: Props = $props();

  function isSelected(sequence: number): boolean {
    return selectedSequences?.has(sequence) ?? false;
  }
</script>

{#snippet trackRow(track: CatalogTrackDto, depth: number)}
  {#if track.type === 'heading'}
    <li class={cn('pt-3 pb-1 first:pt-0', depth > 0 && 'pl-4')}>
      <h3 class="text-title-3 font-semibold md:text-sm">{track.title}</h3>
    </li>
    {#each track.subTracks as sub (sub.sequence + ':' + (sub.position ?? '') + ':' + sub.title)}
      {@render trackRow(sub, depth + 1)}
    {/each}
  {:else}
    <li
      class={cn(
        'border-separator flex flex-col gap-0.5 border-b py-2 last:border-b-0',
        depth > 0 && 'pl-4',
        selectable && isSelected(track.sequence) && 'bg-accent'
      )}
    >
      <div class="flex items-center gap-2 md:items-baseline md:gap-3">
        {#if selectable && onToggleTrack}
          <label
            class="relative grid size-11 shrink-0 place-items-center pointer-coarse:after:absolute pointer-coarse:after:-inset-1.5 pointer-coarse:after:content-['']"
          >
            <input
              type="checkbox"
              class="size-[18px] shrink-0 rounded border border-(--border) accent-primary disabled:cursor-not-allowed"
              checked={isSelected(track.sequence)}
              disabled={track.owned}
              aria-label={`Select ${track.title}`}
              onchange={() => onToggleTrack(track.sequence)}
            />
          </label>
        {/if}
        <span class="text-muted-foreground text-footnote w-10 shrink-0 tabular-nums md:text-xs"
          >{track.position ?? ''}</span
        >
        <span class="text-body min-w-0 flex-1 md:text-sm">
          <span class="inline-flex max-w-full items-center gap-2">
            <span class="truncate">{track.title}</span>
            <CatalogOwnedBadge owned={track.owned} compact class="shrink-0" />
          </span>
        </span>
        <span class="text-muted-foreground text-footnote shrink-0 tabular-nums md:text-xs">
          {catalogTrackDuration(track)}
        </span>
      </div>
      {#if track.credits.length > 0}
        <p
          class={cn(
            'text-muted-foreground text-caption-2 md:text-[11px]',
            selectable ? 'pl-[5.75rem] md:pl-[6rem]' : 'pl-[3.25rem]'
          )}
        >
          {track.credits
            .map((c) => {
              const name = creditDisplayName(c);
              return c.role ? `${name} (${c.role})` : name;
            })
            .join(' · ')}
        </p>
      {/if}
      {#if track.subTracks.length > 0}
        <ul class="pl-2">
          {#each track.subTracks as sub (sub.sequence + ':' + (sub.position ?? '') + ':' + sub.title)}
            {@render trackRow(sub, depth + 1)}
          {/each}
        </ul>
      {/if}
    </li>
  {/if}
{/snippet}

{#if tracks.length > 0}
  <ul class={cn('flex flex-col', className)} aria-label="Tracklist">
    {#each tracks as track (track.sequence + ':' + (track.position ?? '') + ':' + track.title)}
      {@render trackRow(track, 0)}
    {/each}
  </ul>
{/if}