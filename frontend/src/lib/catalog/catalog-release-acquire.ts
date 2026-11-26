import type { CatalogAcquireResultDto } from '#lib/catalog/types.ts';

export type CatalogTracklistItem = {
  sequence: number;
  position: string | null;
  title: string;
  type: string;
  owned: boolean;
  subTracks: CatalogTracklistItem[];
};

/** Human summary for edition or per-track acquire toasts. */
export function catalogAcquireSummary(result: CatalogAcquireResultDto): string {
  const parts = [
    result.queued > 0 ? `${result.queued} queued` : '',
    (result.alreadyOwned ?? 0) > 0 ? `${result.alreadyOwned} owned` : '',
    (result.alreadyQueued ?? 0) > 0 ? `${result.alreadyQueued} already queued` : '',
    (result.capped ?? 0) > 0 ? `${result.capped} capped` : ''
  ].filter(Boolean);
  return parts.length > 0 ? parts.join(' · ') : (result.message ?? 'No tracks queued');
}

export type CatalogAcquireTrackPayload = { sequence: number; position: string | null };

export function flattenAudioTracks(tracks: CatalogTracklistItem[]) {
  const out: { sequence: number; position: string | null; title: string; owned: boolean }[] = [];
  const walk = (items: CatalogTracklistItem[]) => {
    for (const t of items) {
      if (t.type === 'track')
        out.push({ sequence: t.sequence, position: t.position, title: t.title, owned: t.owned });
      if (t.subTracks.length) walk(t.subTracks);
    }
  };
  walk(tracks);
  return out;
}

export type CatalogTrackAcquirePlan =
  | { mode: 'legacy' }
  | { mode: 'per-track'; tracks: CatalogAcquireTrackPayload[] }
  | { mode: 'abort'; message: string };

/** Selection → API payload: any row selected must not fall back to legacy whole-edition acquire. */
export function planCatalogTrackAcquire(
  selectedTrackSequences: ReadonlySet<number>,
  tracklist: CatalogTracklistItem[]
): CatalogTrackAcquirePlan {
  if (selectedTrackSequences.size === 0) return { mode: 'legacy' };

  const audio = flattenAudioTracks(tracklist).filter((t) => !t.owned);
  const selected = audio.filter((t) => selectedTrackSequences.has(t.sequence));
  if (selected.length === 0) {
    return {
      mode: 'abort',
      message:
        'None of the selected rows are queueable tracks. Pick audio tracks, or clear the selection.'
    };
  }

  return {
    mode: 'per-track',
    tracks: selected.map((t) => ({ sequence: t.sequence, position: t.position }))
  };
}
