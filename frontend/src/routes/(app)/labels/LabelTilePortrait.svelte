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

<style>
  .art {
    position: relative;
    display: grid;
    place-items: center;
    overflow: hidden;
    width: 100%;
    aspect-ratio: 1;
    margin-bottom: 0.5rem;
    flex: none;
    border-radius: 50%;
    background: var(--muted);
    color: var(--muted-foreground);
  }
  .art img {
    position: absolute;
    inset: 0;
    width: 100%;
    height: 100%;
    object-fit: cover;
  }
  @media (max-width: 600px) {
    .art {
      width: 3rem;
      grid-row: span 2;
      margin: 0;
    }
  }
</style>
