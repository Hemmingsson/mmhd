<script lang="ts">
  import ArtistDiscographyV2 from './ArtistDiscographyV2.svelte';
  import DiscogsEditions from '#lib/catalog/components/DiscogsEditions.svelte';
  import type { ArtistPageState } from '#lib/stores/artist-page.svelte.ts';
  import type { LibraryProfile } from '#lib/library/library-profile.ts';
  import type { ArtistRelease } from '#lib/api-client.ts';

  let {
    profile,
    state,
    hrefFor,
    compact
  }: {
    profile: Promise<LibraryProfile | null>;
    state: ArtistPageState;
    hrefFor: (release: ArtistRelease) => string | null;
    compact: boolean;
  } = $props();
</script>

<!-- Keep ready releases and their filters mounted as the independent profile arrives. -->
<ArtistDiscographyV2 {state} {hrefFor} {compact} />
{#await profile then data}
  {#if data?.discogsId}
    {#key data.discogsId}<DiscogsEditions kind="artist" id={data.discogsId} listenContext />{/key}
  {/if}
{:catch}
  <!-- The discography remains usable when the optional profile is unavailable. -->
{/await}
