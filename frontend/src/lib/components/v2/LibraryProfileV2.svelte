<script lang="ts">
  import CatalogImageGallery from '#lib/catalog/components/CatalogImageGallery.svelte';
  import { libraryProfileCatalogHref, profileLinkInAppHref } from '#lib/catalog/links.ts';
  import {
    countryName,
    fetchLibraryProfile,
    profileParts,
    type ProfileLink
  } from '#lib/library/library-profile.ts';
  let {
    kind,
    name,
    lookup
  }: { lookup?: ReturnType<typeof fetchLibraryProfile>; kind: 'artist' | 'label'; name: string } =
    $props();
  const profile = $derived(lookup ?? fetchLibraryProfile(kind, name));
  function linkName(url: string) {
    return new URL(url).hostname.replace(/^www\./, '');
  }
</script>

{#snippet related(title: string, links: ProfileLink[], entity: 'artist' | 'label')}
  {#if links.length}<div>
      <dt>{title}</dt>
      <dd>
        {#each links as link, i (link.url)}
          {#if i > 0},
          {/if}{@const href = profileLinkInAppHref(link, { entity })}{#if href}<a href={href}
              >{link.name}</a
            >{:else}{link.name}{/if}
        {/each}
      </dd>
    </div>{/if}
{/snippet}

{#await profile}
  <p class="text-muted-foreground text-sm">Loading profile…</p>
{:then data}
  {#if data}
    <section aria-label="{kind} profile" class="profile">
      {#if data.images?.length}
        <div class="w-40">
          {#key data.catalogId}<CatalogImageGallery images={data.images} />{/key}
        </div>
      {:else if data.image}
        <a class="portrait" href={data.image} target="_blank" rel="noreferrer">
          <img
            src={data.image}
            alt="{name} profile"
            loading="lazy"
            onerror={(e) => ((e.currentTarget as HTMLImageElement).hidden = true)}
          />
        </a>
      {/if}
      <dl>
        {#if data.realName}<div>
            <dt>Real name</dt>
            <dd>{data.realName}</dd>
          </div>{/if}
        {#if data.country}<div>
            <dt>Country</dt>
            <dd>{countryName(data.country)}</dd>
          </div>{/if}
        {#if data.profile}<div>
            <dt>Profile</dt>
            <dd class="whitespace-pre-line">
              {#each profileParts(data.profile) as part, i (i)}{#if part.href}<a href={part.href}
                    >{part.text}</a
                  >{:else}{part.text}{/if}{/each}
            </dd>
          </div>{/if}
        {@render related('Parent label', data.parent ? [data.parent] : [], 'label')}
        {@render related('Aliases', data.aliases, 'artist')}
        {@render related('In groups', data.groups, 'artist')}
        {@render related('Members', data.members ?? [], 'artist')}
        {@render related('Sublabels', data.sublabels ?? [], 'label')}
        {#if data.variations.length}<div>
            <dt>Name variations</dt>
            <dd>{data.variations.join(', ')}</dd>
          </div>{/if}
        {@const catalogHref = libraryProfileCatalogHref(kind, data)}
        {#if data.links.length || catalogHref}<div>
            <dt>Links</dt>
            <dd class="flex flex-wrap gap-x-3">
              {#if catalogHref}<a href={catalogHref}>Open in catalog</a>{/if}
              {#each data.links as link (link)}<a href={link} target="_blank" rel="noreferrer"
                  >{linkName(link)} ↗</a
                >{/each}
            </dd>
          </div>{/if}
      </dl>
    </section>
  {:else}
    <p class="text-muted-foreground text-sm">No confirmed Discogs {kind} profile.</p>
  {/if}
{:catch}
  <p class="text-muted-foreground text-sm">Profile information is temporarily unavailable.</p>
{/await}

<style>
  .profile {
    display: flex;
    align-items: flex-start;
    gap: 1rem;
    flex-wrap: wrap;
  }
  .portrait img {
    width: clamp(6rem, 16vw, 10rem);
    max-height: 12rem;
    object-fit: contain;
    border-radius: 0.4rem;
  }
  dl {
    flex: 1;
    min-width: min(100%, 16rem);
    display: grid;
    gap: 0.5rem;
  }
  dl div {
    display: grid;
    grid-template-columns: minmax(5rem, 7rem) 1fr;
    gap: 0.75rem;
  }
  dt {
    color: var(--muted-foreground);
  }
  dd {
    min-width: 0;
    overflow-wrap: anywhere;
  }
  a {
    color: var(--primary);
    text-decoration: underline;
    text-underline-offset: 0.15em;
  }
</style>
