<script lang="ts">
  import { addEditionTag } from '#lib/catalog/api.ts';

  let { id, tags }: { id: number; tags: string[] } = $props();
  let term = $state('');
  let added = $state<string[]>([]);
  let error = $state('');
  let saving = $state(false);
  const visible = $derived([...new Set([...tags, ...added])]);

  async function submit(event: SubmitEvent) {
    event.preventDefault();
    const value = term.trim();
    if (!value || saving) return;
    saving = true;
    error = '';
    try {
      await addEditionTag(id, value);
      added = [...added, value];
      term = '';
    } catch (cause) {
      error = cause instanceof Error ? cause.message : 'Could not save tag';
    } finally {
      saving = false;
    }
  }
</script>

<section>
  <h2 class="font-semibold">My tags</h2>
  {#if visible.length}<p>{visible.join(', ')}</p>{/if}
  <form onsubmit={submit} class="flex items-center gap-2">
    <input
      aria-label="Personal tag"
      placeholder="Personal tag"
      maxlength="128"
      bind:value={term}
      disabled={saving}
      class="border-separator rounded border px-2 py-1"
    />
    <button type="submit" disabled={saving || !term.trim()}>Add tag</button>
  </form>
  {#if error}<p role="alert">{error}</p>{/if}
</section>
