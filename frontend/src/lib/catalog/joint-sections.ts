import type { AcquireReleasesResult } from '#lib/api-client.ts';
import type {
  CatalogJointSectionDto,
  CatalogJointSource,
  CatalogSpotifyQueueResult
} from './types.ts';

export const JOINT_SOURCES: readonly CatalogJointSource[] = ['spotify', 'deezer'];

export const JOINT_SOURCE_LABEL: Record<CatalogJointSource, string> = {
  spotify: 'Spotify',
  deezer: 'Deezer'
};

export type JointSectionState =
  | { source: CatalogJointSource; state: 'loading' }
  | { source: CatalogJointSource; state: 'loaded'; section: CatalogJointSectionDto };

/** Loads one provider section; a network/HTTP error becomes a `failed` section for that source alone. */
export async function loadJointSection(
  source: CatalogJointSource,
  name: string,
  fetchSection: (source: CatalogJointSource, name: string) => Promise<CatalogJointSectionDto>
): Promise<CatalogJointSectionDto> {
  try {
    return await fetchSection(source, name);
  } catch {
    return {
      source,
      status: 'failed',
      matchedName: null,
      matchedId: null,
      releases: [],
      message: 'This source could not be read right now.'
    };
  }
}

/**
 * Loads every source independently: a request that throws becomes a `failed` section for that source
 * alone, so one provider being down never hides the others. `onSection` is called as each lands.
 */
export async function loadJointSections(
  name: string,
  fetchSection: (source: CatalogJointSource, name: string) => Promise<CatalogJointSectionDto>,
  onSection: (section: CatalogJointSectionDto) => void
): Promise<void> {
  await Promise.all(
    JOINT_SOURCES.map(async (source) => {
      onSection(await loadJointSection(source, name, fetchSection));
    })
  );
}

/** A disabled source (switched off, or no credentials) is not shown at all. */
export function isSectionVisible(state: JointSectionState): boolean {
  return state.state === 'loading' || state.section.status !== 'disabled';
}

/** What a section says when it has no release rows. */
export function jointSectionNote(section: CatalogJointSectionDto): string | null {
  switch (section.status) {
    case 'failed':
      return section.message ?? 'This source could not be read right now.';
    case 'unmatched':
      return `No ${JOINT_SOURCE_LABEL[section.source]} artist matches this name.`;
    case 'ok':
      return section.releases.length === 0 ? 'No releases listed.' : null;
    default:
      return null;
  }
}

export type JointAcquireOutcome = {
  tone: 'success' | 'info' | 'error';
  message: string;
  done: boolean;
};

/** Summarizes an in-app "Get" result for either Deezer or Spotify without dropping per-release errors. */
export function summarizeJointAcquire(
  result:
    | { source: 'deezer'; data: AcquireReleasesResult }
    | { source: 'spotify'; data: CatalogSpotifyQueueResult }
): JointAcquireOutcome {
  if (result.source === 'spotify') {
    const { data } = result;
    if (data.error && data.queued === 0) {
      return { tone: 'error', message: data.error, done: false };
    }
    if (data.queued > 0) {
      return {
        tone: 'success',
        message: `${data.queued} track${data.queued === 1 ? '' : 's'} queued`,
        done: data.capped === 0
      };
    }
    if (data.alreadyQueued > 0) {
      return { tone: 'info', message: 'Already in queue', done: true };
    }
    if (data.alreadyOwned > 0) {
      return { tone: 'info', message: 'Already in library', done: true };
    }
    return { tone: 'info', message: 'Nothing new to queue', done: false };
  }

  const { data } = result;
  const first = data.results[0];
  if (first?.error && data.queued === 0) {
    return { tone: 'error', message: first.error, done: false };
  }
  if (data.queued > 0) {
    return {
      tone: 'success',
      message: `${data.queued} track${data.queued === 1 ? '' : 's'} queued`,
      done: data.capped === 0
    };
  }
  if (first && first.alreadyQueued > 0) {
    return { tone: 'info', message: 'Already in queue', done: true };
  }
  if (first && first.alreadyOwned > 0) {
    return { tone: 'info', message: 'Already in library', done: true };
  }
  return { tone: 'info', message: 'Nothing new to queue', done: false };
}
