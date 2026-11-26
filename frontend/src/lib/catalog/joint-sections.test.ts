import { describe, expect, it } from 'vitest';
import {
  isSectionVisible,
  jointSectionNote,
  loadJointSection,
  loadJointSections,
  summarizeJointAcquire,
  type JointSectionState
} from './joint-sections.ts';
import type { CatalogJointSectionDto, CatalogJointSource } from './types.ts';

function section(
  source: CatalogJointSource,
  over: Partial<CatalogJointSectionDto> = {}
): CatalogJointSectionDto {
  return {
    source,
    status: 'ok',
    matchedName: 'Artist B',
    matchedId: '1',
    releases: [],
    message: null,
    ...over
  };
}

describe('loadJointSections', () => {
  it('shows the other sources when one provider fails', async () => {
    const landed: CatalogJointSectionDto[] = [];
    await loadJointSections(
      'Artist B',
      async (source) => {
        if (source === 'deezer') throw new Error('503');
        return section(source, {
          releases: [
            {
              key: 'album:x',
              kind: 'album',
              title: 'X',
              year: 2020,
              coverUrl: null,
              owned: false,
              editionIds: ['s1']
            }
          ]
        });
      },
      (s) => landed.push(s)
    );
    const bySource = Object.fromEntries(landed.map((s) => [s.source, s]));
    expect(bySource.deezer.status).toBe('failed');
    expect(bySource.spotify.status).toBe('ok');
    expect(bySource.spotify.releases).toHaveLength(1);
  });

  it('asks each source for the same artist name, one request per source', async () => {
    const asked: string[] = [];
    await loadJointSections(
      'Artist B',
      async (source, name) => {
        asked.push(`${source}:${name}`);
        return section(source);
      },
      () => {}
    );
    expect(asked.toSorted()).toEqual(['deezer:Artist B', 'spotify:Artist B']);
  });

  it('retries one failed source without touching the others', async () => {
    const retried = await loadJointSection('deezer', 'Artist B', async (source) =>
      section(source, { matchedName: 'Artist B (Recovered)' })
    );
    expect(retried.status).toBe('ok');
    expect(retried.matchedName).toBe('Artist B (Recovered)');
  });
});

describe('section visibility and notes', () => {
  it('hides a disabled source but keeps loading, failed and unmatched ones', () => {
    const state = (s: CatalogJointSectionDto): JointSectionState => ({
      source: s.source,
      state: 'loaded',
      section: s
    });
    expect(isSectionVisible({ source: 'spotify', state: 'loading' })).toBe(true);
    expect(isSectionVisible(state(section('spotify', { status: 'disabled' })))).toBe(false);
    expect(isSectionVisible(state(section('spotify', { status: 'failed' })))).toBe(true);
    expect(isSectionVisible(state(section('deezer', { status: 'unmatched' })))).toBe(true);
  });

  it('explains an empty section', () => {
    expect(jointSectionNote(section('deezer', { status: 'unmatched' }))).toContain('Deezer');
    expect(jointSectionNote(section('spotify', { status: 'failed' }))).toContain('could not');
    expect(jointSectionNote(section('spotify'))).toBe('No releases listed.');
  });
});

describe('summarizeJointAcquire', () => {
  it('surfaces Deezer per-release errors instead of a false success', () => {
    const outcome = summarizeJointAcquire({
      source: 'deezer',
      data: {
        queued: 0,
        capped: 0,
        skippedReleases: 0,
        jobStarted: false,
        results: [
          {
            key: 'album:x',
            title: null,
            queued: 0,
            requeued: 0,
            alreadyOwned: 0,
            alreadyQueued: 0,
            capped: 0,
            error: 'The catalog did not return this release’s tracklist.'
          }
        ]
      }
    });
    expect(outcome).toEqual({
      tone: 'error',
      message: 'The catalog did not return this release’s tracklist.',
      done: false
    });
  });

  it('marks fully queued Spotify and Deezer releases as done', () => {
    expect(
      summarizeJointAcquire({
        source: 'spotify',
        data: {
          queued: 3,
          capped: 0,
          alreadyOwned: 0,
          alreadyQueued: 0,
          jobStarted: true,
          title: 'Discovery',
          error: null
        }
      })
    ).toEqual({ tone: 'success', message: '3 tracks queued', done: true });

    expect(
      summarizeJointAcquire({
        source: 'spotify',
        data: {
          queued: 0,
          capped: 0,
          alreadyOwned: 0,
          alreadyQueued: 5,
          jobStarted: false,
          title: 'Discovery',
          error: null
        }
      })
    ).toEqual({ tone: 'info', message: 'Already in queue', done: true });
  });
});
