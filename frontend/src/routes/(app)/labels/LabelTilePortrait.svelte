<script lang="ts">
  import { onMount } from 'svelte';
  import type { LabelPortraitRequest } from '#lib/library/label-portraits.ts';

  let {
    name,
    loadPortrait
  }: { name: string; loadPortrait?: (name: string) => LabelPortraitRequest } = $props();
  let portrait = $state<string | null>(null);

  onMount(() => {
    let current = true;
    if (loadPortrait) {
      const request = loadPortrait(name);
      void request.promise.then((url) => {
        if (current) portrait = url;
      });
      return () => {
        current = false;
        request.release();
      };
    }
    return () => {
      current = false;
    };
  });
</script>

<span class="art circle" aria-hidden="true">
  <span>{name.trim().slice(0, 1) || '♪'}</span>
  {#if portrait}
    <img src={portrait} alt="" width="160" height="160" loading="lazy" decoding="async" />
  {/if}
</span>
