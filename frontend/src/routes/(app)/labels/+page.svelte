<script lang="ts">
  import { onDestroy } from 'svelte';
  import { isAdmin } from '#lib/auth/capabilities.ts';
  import { page } from '$app/state';
  import { songsStore } from '#lib/stores/songs.svelte.ts';
  import { groupByLabel } from '#lib/library/labels.ts';
  import { createLabelPortraitLoader } from '#lib/library/label-portraits.ts';
  import PageToolbarV2 from '#lib/components/v2/PageToolbarV2.svelte';
  import LabelPage from './LabelPage.svelte';

  const requested = $derived(page.url.searchParams.get('name')?.trim());
  const groups = $derived(groupByLabel(songsStore.albums));
  const portraitLoader = createLabelPortraitLoader();
  const loadPortrait = $derived(isAdmin(page.data.user) ? portraitLoader.load : undefined);
  onDestroy(() => portraitLoader.destroy());
  $effect(() => {
    songsStore.revalidate();
    songsStore.startLive();
    return () => songsStore.stopLive();
  });
</script>

<div class="h-full overflow-y-auto">
  <PageToolbarV2 title={requested || 'Labels'} />
  <LabelPage
    {groups}
    {requested}
    loading={songsStore.isLoading}
    error={songsStore.error}
    retry={() => songsStore.revalidate()}
    {loadPortrait}
  />
</div>
