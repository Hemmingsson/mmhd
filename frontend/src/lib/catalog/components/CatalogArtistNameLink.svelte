<script lang="ts">
  import { listenEntityHref } from '#lib/catalog/links.ts';

  type Props = {
    name: string;
    class?: string;
  };
  const { name, class: className }: Props = $props();

  const href = $derived(listenEntityHref('artist', name));
</script>

{#if href}<a {href} class={className ?? 'text-primary hover:underline'}>{name}</a>{:else}{name}{/if}
