<script lang="ts">
  import type { CatalogJointReleaseDto, CatalogJointSource } from '#lib/catalog/types.ts';
  import { JOINT_SOURCE_LABEL } from '#lib/catalog/joint-sections.ts';
  import CatalogOwnedBadge from './CatalogOwnedBadge.svelte';
  import { Button } from '#lib/components/ui/button/index.ts';

  const {
    release,
    source,
    canAcquire = false,
    busy = false,
    isQueued = false,
    onget
  }: {
    release: CatalogJointReleaseDto;
    source: CatalogJointSource;
    canAcquire?: boolean;
    busy?: boolean;
    isQueued?: boolean;
    onget: () => void;
  } = $props();
</script>

<li class="flex items-center gap-3 rounded-xl p-2">
  <div class="bg-muted size-14 shrink-0 overflow-hidden rounded-md md:size-16" aria-hidden="true">
    {#if release.coverUrl}
      <img src={release.coverUrl} alt="" loading="lazy" class="size-full object-cover" />
    {/if}
  </div>
  <div class="min-w-0 flex-1">
    <p class="text-body truncate md:text-sm">{release.title}</p>
    <p class="text-muted-foreground text-footnote truncate md:text-xs">
      {[release.year, release.kind].filter(Boolean).join(' · ')}
    </p>
    <CatalogOwnedBadge owned={release.owned} compact />
  </div>
  {#if canAcquire && !release.owned}
    <Button
      variant="gray"
      class="shrink-0 rounded-full"
      disabled={busy || isQueued || release.editionIds.length === 0}
      onclick={onget}
      aria-label="{isQueued ? 'Queued' : 'Get'} {release.title} from {JOINT_SOURCE_LABEL[source]}"
    >
      {isQueued ? 'Queued' : 'Get'}
    </Button>
  {/if}
</li>
