<script lang="ts">
  import { getAbortSignal } from 'svelte';
  import CatalogImageGallery from '#lib/catalog/components/CatalogImageGallery.svelte';
  import { SvelteMap, MediaQuery } from 'svelte/reactivity';
  import { page } from '$app/state';
  import { isAdmin } from '#lib/auth/capabilities.ts';
  import DiscogsEditions from '#lib/catalog/components/DiscogsEditions.svelte';
  import CatalogArtistNameLink from '#lib/catalog/components/CatalogArtistNameLink.svelte';
  import { profileLinkInAppHref } from '#lib/catalog/links.ts';
  import {
    fetchLibraryProfile,
    countryName,
    profileParts,
    type LibraryProfile
  } from '#lib/library/library-profile.ts';
  import { groupByLabel, recordLabels } from '#lib/library/labels.ts';
  import { coverThumbUrl } from '#lib/api-client.ts';
  import type { LabelPortraitRequest } from '#lib/library/label-portraits.ts';
  import VirtualizedRows from '#lib/components/v2/VirtualizedRows.svelte';
  import LabelTilePortrait from './LabelTilePortrait.svelte';
  type Group = ReturnType<typeof groupByLabel>[number];
  type Album = Group['albums'][number];
  let {
    groups,
    requested,
    loading,
    error,
    retry,
    loadPortrait
  }: {
    groups: Group[];
    requested?: string;
    loading: boolean;
    error: string | null;
    retry: () => void;
    loadPortrait?: (name: string) => LabelPortraitRequest;
  } = $props();
  let search = $state('');
  const key = (s?: string | null) => (s ?? '').trim().toLowerCase();
  const phoneList = new MediaQuery('(max-width: 600px)');
  const tabletGrid = new MediaQuery('(min-width: 768px)');
  const largeGrid = new MediaQuery('(min-width: 1024px)');
  const wideGrid = new MediaQuery('(min-width: 1280px)');
  const columns = $derived(
    phoneList.current
      ? 1
      : wideGrid.current
        ? 7
        : largeGrid.current
          ? 5
          : tabletGrid.current
            ? 4
            : 2
  );
  const estimateTileSize = $derived(phoneList.current ? 62 : 220);
  const selected = $derived(groups.find((g) => key(g.name) === key(requested)));
  let sort = $state<'newest' | 'oldest' | 'title'>('newest');
  const releases = $derived(
    (selected?.albums ?? []).toSorted((a, b) => {
      const ad = a.releaseDate || a.year?.toString(),
        bd = b.releaseDate || b.year?.toString();
      if (sort !== 'title') {
        if (!ad && bd) return 1;
        if (ad && !bd) return -1;
        const order = (ad ?? '').localeCompare(bd ?? '');
        if (order) return sort === 'newest' ? -order : order;
      }
      return a.title.localeCompare(b.title) || a.artist.localeCompare(b.artist);
    })
  );
  const visible = $derived(groups.filter((g) => key(g.name).includes(key(search))));
  const tracks = $derived.by(() => {
    const result = new SvelteMap<number, { song: Album['songs'][number]; album: Album }>();
    for (const album of selected?.albums ?? []) {
      for (const song of album.songs) {
        if (
          recordLabels(song.label || album.label).some(
            (label) => key(label) === key(selected?.name)
          )
        ) {
          result.set(song.id, { song, album });
        }
      }
    }
    return [...result.values()];
  });
  const artists = $derived.by(() => {
    const names = new SvelteMap<string, string>();
    for (const { song } of tracks) {
      for (const name of recordLabels(song.artists || song.artist)) names.set(key(name), name);
    }
    return [...names.values()].sort((a, b) => a.localeCompare(b));
  });
  let attempt = $state(0);
  const profile = $derived.by(() => {
    void attempt;
    const name = requested;
    if (!name || !isAdmin(page.data.user)) return null;
    return fetchLibraryProfile('label', name, getAbortSignal());
  });
</script>

{#snippet heading(name: string, data: LibraryProfile | null)}
  <header>
    {#if data?.images?.length}<div class="w-40 shrink-0">
        {#key data.catalogId}<CatalogImageGallery images={data.images} />{/key}
      </div>
    {:else if data?.image}<img class="logo" src={data.image} alt={name + ' logo'} />{/if}
    <div>
      <h1>{name}</h1>
      {#if data?.country}<p>{countryName(data.country)}</p>{/if}
      {#if data?.profile}<p class="bio">
          {#each profileParts(data.profile) as part, i (i)}{#if part.href}<a href={part.href}
                >{part.text}</a
              >{:else}{part.text}{/if}{/each}
        </p>{/if}
      {#if data?.parent}
        {@const parentHref = profileLinkInAppHref(data.parent, {
          entity: 'label'
        })}
        <p>
          Parent label · {#if parentHref}<a href={parentHref}>{data.parent.name}</a>{:else}{data
              .parent.name}{/if}
        </p>
      {/if}
      {#if data?.sublabels?.length}<p>
          Sublabels · {#each data.sublabels as child, i (child.url)}{#if i},
            {/if}{@const childHref = profileLinkInAppHref(child, {
              entity: 'label'
            })}{#if childHref}<a href={childHref}>{child.name}</a>{:else}{child.name}{/if}{/each}
        </p>{/if}
      {#if selected}<small
          >{selected.albums.length} albums · {tracks.length} tracks · {artists.length} artists in your
          library</small
        >{/if}
    </div>
  </header>
{/snippet}

{#snippet image(name: string | null | undefined, url: string | null | undefined, circle: boolean)}
  <span class={['art', { circle }]} aria-hidden="true">
    <span>{name?.trim().slice(0, 1) || '♪'}</span>
    {#if url}{#key url}<img
          src={coverThumbUrl(url, 96) ?? url}
          alt=""
          width="44"
          height="44"
          loading="lazy"
          decoding="async"
          onerror={(e) => ((e.currentTarget as HTMLImageElement).hidden = true)}
        />{/key}{/if}
  </span>
{/snippet}

<section class="label-page">
  {#if requested}
    <a href="/labels">All labels</a>
    {#await profile}
      {@render heading(requested, null)}
    {:then data}
      {@render heading(requested, data)}
    {:catch}
      {@render heading(requested, null)}
      <button onclick={() => attempt++}>Retry loading Discogs label</button>
    {/await}
    {#if selected}
      <div class="releases-heading">
        <h2>In your library</h2>
        <label
          >Sort <select bind:value={sort}>
            <option value="newest">Newest first</option><option value="oldest">Oldest first</option
            ><option value="title">Title A–Z</option>
          </select></label
        >
      </div>
      <VirtualizedRows
        items={releases}
        columns={1}
        estimateSize={64}
        keyFor={(album) => album.key}
        rowClass="block"
      >
        {#snippet children(album)}
          <a class="item" href={'/library?album=' + encodeURIComponent(album.key)}>
            {@render image(album.title, album.coverUrl, false)}
            <span
              ><strong>{album.title}</strong><small
                >{[album.artist, album.year].filter(Boolean).join(' · ')}</small
              ></span
            >
          </a>
        {/snippet}
      </VirtualizedRows>
      <h2>Tracks</h2>
      {#if tracks.length}
        <VirtualizedRows
          items={tracks}
          columns={1}
          estimateSize={64}
          keyFor={(track) => String(track.song.id)}
          rowClass="block"
        >
          {#snippet children({ song, album })}
            <a class="item" href={'/library?song=' + song.id}>
              {@render image(song.title, album.coverUrl, false)}
              <span
                ><strong>{song.title}</strong><small
                  >{[song.artist, album.title].filter(Boolean).join(' · ')}</small
                ></span
              >
            </a>
          {/snippet}
        </VirtualizedRows>
      {:else}<p>No credited tracks.</p>{/if}
      <h2>Artists</h2>
      {#if artists.length}
        <VirtualizedRows
          items={artists}
          columns={1}
          estimateSize={64}
          keyFor={(name) => name}
          rowClass="block"
        >
          {#snippet children(name)}
            <div class="item">
              <a href={'/library?artist=' + encodeURIComponent(name)} class="shrink-0">
                {@render image(
                  name,
                  '/api/mh/api/artists/image?v=2&name=' + encodeURIComponent(name),
                  true
                )}
              </a>
              <strong><CatalogArtistNameLink {name} /></strong>
            </div>
          {/snippet}
        </VirtualizedRows>
      {:else}<p>No credited artists.</p>{/if}
    {:else if loading}<p>Loading library…</p>{:else if error}<button onclick={retry}
        >Retry loading library</button
      >{:else}<p>No releases in your library have this label.</p>{/if}
    {#await profile then data}
      {#if data?.discogsId}{#key data.discogsId}<DiscogsEditions
            id={data.discogsId}
            listenContext
          />{/key}
      {:else if isAdmin(page.data.user)}<p>No confirmed Discogs label.</p>{/if}
    {:catch}
      <!-- The profile section above owns the retry action. -->
    {/await}
  {:else if loading && !groups.length}<p>Loading labels…</p>
  {:else if error && !groups.length}<button onclick={retry}>Retry loading labels</button>
  {:else}
    <input
      type="search"
      placeholder="Search labels"
      aria-label="Search labels"
      bind:value={search}
    />
    <VirtualizedRows
      items={visible}
      {columns}
      estimateSize={estimateTileSize}
      gap={phoneList.current ? 0 : 20}
      keyFor={(group) => group.name}
      class="tiles"
      rowClass="grid grid-cols-1 gap-x-5 pb-0 min-[601px]:grid-cols-2 md:grid-cols-4 lg:grid-cols-5 xl:grid-cols-7"
    >
      {#snippet children(group)}
        <a class="tile" href={'/labels?name=' + encodeURIComponent(group.name)}>
          <LabelTilePortrait name={group.name} {loadPortrait} />
          <strong>{group.name}</strong><small
            >{group.albums.length} {group.albums.length === 1 ? 'album' : 'albums'}</small
          >
        </a>
      {/snippet}
    </VirtualizedRows>
    {#if visible.length === 0}<p>No matching labels.</p>{/if}
  {/if}
</section>

<style>
  .releases-heading {
    margin-top: 1.75rem;
    display: flex;
    gap: 1rem;
    align-items: baseline;
    justify-content: space-between;
  }
  .releases-heading h2 {
    margin: 0;
  }
  .label-page {
    padding: 1rem clamp(1rem, 3vw, 2rem) 5rem;
    max-width: 74rem;
    margin: auto;
  }
  a {
    color: inherit;
    text-decoration: none;
  }
  a:hover strong {
    text-decoration: underline;
  }
  header,
  .item {
    display: flex;
    align-items: center;
    gap: 1rem;
  }
  header {
    padding: 1.5rem 0;
    gap: clamp(1rem, 3vw, 2rem);
  }
  h1 {
    font-size: clamp(1.8rem, 5vw, 3rem);
    line-height: 1.05;
    font-weight: 750;
    overflow-wrap: anywhere;
  }
  h2 {
    font-size: 1.35rem;
    font-weight: 700;
    margin: 1.75rem 0 0.4rem;
  }
  small,
  header p {
    display: block;
    color: var(--muted-foreground);
    margin-top: 0.2rem;
  }
  .item {
    min-height: 3.8rem;
    border-bottom: 1px solid var(--border);
    padding: 0.4rem 0;
  }
  .art {
    position: relative;
    display: grid;
    place-items: center;
    overflow: hidden;
    background: var(--muted);
    color: var(--muted-foreground);
    width: 2.8rem;
    aspect-ratio: 1;
    flex: none;
    border-radius: 0.4rem;
  }
  .art img {
    position: absolute;
    inset: 0;
    width: 100%;
    height: 100%;
    object-fit: cover;
  }
  .art :global(img[hidden]) {
    display: none;
  }
  .circle {
    border-radius: 50%;
  }
  header .logo {
    object-fit: contain;
    align-self: flex-start;
    max-height: 9rem;
    width: clamp(5rem, 15vw, 9rem);
    font-size: 2rem;
  }
  .bio {
    white-space: pre-line;
    color: inherit;
  }
  header a {
    color: var(--primary);
    text-decoration: underline;
  }
  input {
    width: 100%;
    border: 1px solid var(--border);
    border-radius: 0.5rem;
    padding: 0.6rem 0.8rem;
  }
  :global(.tiles) {
    margin-top: 1.25rem;
  }
  .tile {
    text-align: center;
    min-width: 0;
    overflow-wrap: anywhere;
  }
  .tile .art {
    width: 100%;
    margin-bottom: 0.5rem;
  }
  @media (max-width: 600px) {
    :global(.tiles) {
      margin-top: 0.75rem;
    }
    .tile {
      display: grid;
      grid-template-columns: 3rem 1fr;
      text-align: start;
      column-gap: 0.8rem;
      padding: 0.5rem 0;
      border-bottom: 1px solid var(--border);
    }
    .tile .art {
      grid-row: span 2;
      margin: 0;
    }
    .tile small {
      margin: 0;
    }
  }
</style>
