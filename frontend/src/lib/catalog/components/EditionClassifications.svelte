<script lang="ts">
  import type { CatalogReleaseDetailDto } from '#lib/catalog/types.ts';
  import { classificationBrowseHref } from '#lib/catalog/links.ts';

  type Props = {
    terms: NonNullable<CatalogReleaseDetailDto['classifications']>;
  };
  const { terms }: Props = $props();
</script>

<section aria-labelledby="release-classifications">
  <h2 id="release-classifications" class="text-title-2 mb-2 md:text-lg">Classifications</h2>
  <ul class="text-body flex flex-col gap-1 md:text-sm">
    {#each terms as term, i (term.original + ':' + term.source + ':' + i)}
      {@const href = classificationBrowseHref(term)}
      <li>
        {#if href}
          <a href={href} class="text-primary hover:underline">{term.original}</a>
        {:else}
          {term.original}
        {/if}
        <span class="text-muted-foreground">
          · {term.kind}{#if term.canonical && term.canonical !== term.original}
            · {term.canonical}{/if}
          · {term.source} ({term.field})
        </span>
      </li>
    {/each}
  </ul>
</section>