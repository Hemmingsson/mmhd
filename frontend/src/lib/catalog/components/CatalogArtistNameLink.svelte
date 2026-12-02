<script lang="ts">
  import { fetchLibraryArtistId } from '#lib/catalog/api.ts';
  import { catalogArtistHref as artistPath } from '#lib/catalog/links.ts';

  type Props = {
    name: string;
    class?: string;
  };
  const { name, class: className }: Props = $props();

  const lookup = $derived.by(() => {
    const trimmed = name.trim();
    if (!trimmed) return Promise.resolve(null as number | null);
    return fetchLibraryArtistId(trimmed);
  });
</script>

{#await lookup then id}
  {#if id != null}
    <a href={artistPath(id)} class={className ?? 'text-primary hover:underline'}>{name}</a>
  {:else}
    <span class={className}>{name}</span>
  {/if}
{/await}