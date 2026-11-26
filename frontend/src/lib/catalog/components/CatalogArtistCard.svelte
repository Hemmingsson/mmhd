<script lang="ts">
  import type { CatalogArtistCardDto } from '#lib/catalog/types.ts';
  import { cn } from '#lib/utils.ts';

  type Props = {
    artist: CatalogArtistCardDto;
    href: string;
    class?: string;
  };
  const { artist, href, class: className }: Props = $props();

  const releaseCountLabel = $derived(
    artist.releaseCount > 0
      ? `${artist.releaseCount} release${artist.releaseCount === 1 ? '' : 's'}`
      : null
  );
  const unloaded = $derived(
    artist.fetchState === 'Listed' || artist.fetchState === 'listed'
  );
</script>

<a
  {href}
  class={cn(
    'hover:bg-accent pointer-coarse:active:bg-accent focus-visible:ring-ring flex gap-3 rounded-xl p-2 focus-visible:ring-2 focus-visible:outline-hidden',
    className
  )}
>
  <div
    class="bg-muted relative size-14 shrink-0 overflow-hidden rounded-full md:size-16"
    aria-hidden="true"
  >
    {#if artist.thumbnailUrl}
      <img
        src={artist.thumbnailUrl}
        alt=""
        class="size-full object-cover"
        loading="lazy"
        decoding="async"
      />
    {/if}
  </div>
  <span class="min-w-0 flex-1 self-center">
    <span class="text-headline block truncate md:text-sm md:font-semibold">{artist.name}</span>
    <span class="text-muted-foreground text-subheadline block truncate tabular-nums md:text-xs">
      {#if releaseCountLabel && artist.ownedReleaseCount > 0}
        {releaseCountLabel}
        <span class="text-muted-foreground"> · </span>
        <span class="text-foreground">{artist.ownedReleaseCount} owned</span>
      {:else if releaseCountLabel}
        {releaseCountLabel}
      {:else if artist.ownedReleaseCount > 0}
        <span class="text-foreground">{artist.ownedReleaseCount} owned</span>
        <span class="text-muted-foreground"> · open for full catalog</span>
      {:else if unloaded}
        Open to load discography
      {:else}
        0 releases
      {/if}
    </span>
  </span>
</a>
