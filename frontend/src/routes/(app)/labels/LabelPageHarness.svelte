<script lang="ts">
  import LabelPage from './LabelPage.svelte';
  import { groupByLabel } from '#lib/library/labels.ts';
  type LabelGroup = ReturnType<typeof groupByLabel>[number];

  let { groups }: { groups: LabelGroup[] } = $props();
  let requested = $state('Old label');
</script>

<button type="button" onclick={() => (requested = 'New label')}>Open new label</button>
<LabelPage {groups} {requested} loading={false} error={null} retry={() => {}} />
