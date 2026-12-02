import type { EnrichmentDetail } from './api-client';
import { describe, expect, it } from 'vitest';
import {
  beforeAfterRows,
  extraReviewFields,
  candidatesFromDetail,
  reviewOverrides,
  releaseSuggestions,
  reasonFor,
  confidencePercent,
  providerLabel,
  providerColor,
  providerSearchUrl
} from './review-helpers';

describe('reasonFor', () => {
  it('returns no_fingerprint when the fingerprint is missing', () => {
    expect(reasonFor({ hasFingerprint: false, matchWarnings: [], matchConfidence: 0.5 }).key).toBe(
      'no_fingerprint'
    );
    expect(
      reasonFor({ hasFingerprint: undefined, matchWarnings: [], matchConfidence: 0.5 }).key
    ).toBe('no_fingerprint');
  });

  it('returns multiple_matches when more than one warning is present', () => {
    const r = reasonFor({ hasFingerprint: true, matchWarnings: ['a', 'b'], matchConfidence: 0.5 });
    expect(r.key).toBe('multiple_matches');
  });

  it('returns low_confidence when confidence is below 0.7', () => {
    const r = reasonFor({ hasFingerprint: true, matchWarnings: [], matchConfidence: 0.42 });
    expect(r.key).toBe('low_confidence');
  });

  it('returns below_threshold (not low_confidence) when confidence is >= 0.7', () => {
    // The regression this plan fixes: the old unconditional fallback labelled every
    // mid-confidence row "Low confidence". A >= 0.7 row is now a distinct reason.
    const r = reasonFor({ hasFingerprint: true, matchWarnings: [], matchConfidence: 0.82 });
    expect(r.key).toBe('below_threshold');
    expect(r.label).toBe('Needs review');
  });

  it('returns below_threshold when confidence is unknown but a fingerprint exists', () => {
    const r = reasonFor({ hasFingerprint: true, matchWarnings: [], matchConfidence: null });
    expect(r.key).toBe('below_threshold');
  });
});

describe('confidencePercent', () => {
  it('rounds to a whole-percent string', () => {
    expect(confidencePercent({ matchConfidence: 0.825 })).toBe('83%');
    expect(confidencePercent({ matchConfidence: 0.9 })).toBe('90%');
  });

  it('returns null when confidence is unknown', () => {
    expect(confidencePercent({ matchConfidence: null })).toBeNull();
    expect(confidencePercent({ matchConfidence: undefined })).toBeNull();
  });
});

describe('Discogs provider names', () => {
  it('labels every Discogs match method as Discogs', () => {
    expect(providerLabel('Discogs')).toBe('Discogs');
    expect(providerLabel('Discogs:search')).toBe('Discogs');
    expect(providerColor('Discogs:barcode')).toBe(providerColor('Discogs'));
  });

  it('links a Discogs search', () => {
    expect(providerSearchUrl('Discogs', 'Aphex Twin Xtal')).toBe(
      'https://www.discogs.com/search/?q=Aphex%20Twin%20Xtal&type=all'
    );
  });
});

describe('release tag review', () => {
  it('omits untouched fields, trims edits and sends explicit clears', () => {
    const current = { label: 'Honey Butter Records', catalogNumber: 'HONEY004' };
    expect(reviewOverrides({}, current)).toEqual({});
    expect(reviewOverrides(current, current)).toEqual({});
    expect(reviewOverrides({ label: '  ', catalogNumber: ' HONEY005 ' }, current)).toEqual({
      label: '',
      catalogNumber: 'HONEY005'
    });
    expect(reviewOverrides({ catalogNumber: '' }, {})).toEqual({});
  });

  it('keeps embedded tags visible separately from the provider values to apply', () => {
    const detail: EnrichmentDetail = {
      id: 1,
      fileName: 'Track.mp3',
      sourcePath: 'Track.mp3',
      enrichmentStatus: 'NeedsReview',
      originalMetadataCaptured: true,
      source: { label: 'Embedded label' },
      current: {},
      matchedBy: 'MusicBrainz',
      changeLog: [],
      diff: [],
      providerAttempts: [
        {
          provider: 'MusicBrainz',
          status: 'Matched',
          attemptedAtUtc: '',
          candidate: { label: 'Provider label', catalogNumber: 'HONEY004' }
        }
      ]
    };
    expect(candidatesFromDetail(detail)[0].fields).toMatchObject({
      label: 'Provider label',
      catalogNumber: 'HONEY004'
    });
    expect(beforeAfterRows(detail).find((row) => row.key === 'label')).toMatchObject({
      embedded: 'Embedded label',
      sourceLabel: null
    });
  });

  it('keeps competing pairs separate and identifies where each came from', () => {
    const filenameSuggestion = { label: 'Honey Butter Records', catalogNumber: 'HONEY004' };
    const librarySuggestions = [
      { label: 'Honey Butter Records', catalogNumber: 'HONEY004D', trackCount: 3 },
      { label: 'Another label', catalogNumber: null, trackCount: 1 }
    ];
    expect(releaseSuggestions({ filenameSuggestion, librarySuggestions })).toEqual([
      { ...filenameSuggestion, source: 'Filename' },
      { ...librarySuggestions[0], source: 'Library · 3 tracks' },
      { ...librarySuggestions[1], source: 'Library · 1 track' }
    ]);
  });
});

it('compares saved release metadata and provider suggestions against the embedded selection', () => {
  const detail: EnrichmentDetail = {
    id: 1,
    fileName: 'track.flac',
    sourcePath: 'track.flac',
    enrichmentStatus: 'NeedsReview',
    originalMetadataCaptured: true,
    source: { discNumber: 1 },
    current: { discNumber: 2, genre: 'Electronic', tags: ['Acid', 'Ambient'] },
    changeLog: [],
    diff: [],
    providerAttempts: [
      { provider: 'Deezer', status: 'Matched', attemptedAtUtc: '', candidate: { genre: 'House' } }
    ]
  };
  const candidates = candidatesFromDetail(detail);
  const provider = extraReviewFields(detail, candidates[0].key, candidates);
  expect(provider.find((r) => r.key === 'genre')).toMatchObject({
    final: 'Electronic',
    suggestion: 'Deezer · House'
  });
  const embedded = extraReviewFields(detail, 'embedded', candidates);
  expect(embedded.find((r) => r.key === 'discNumber')?.final).toBe('1');
  expect(embedded.find((r) => r.key === 'genre')?.final).toBe('');
  expect(embedded.find((r) => r.key === 'tags')?.final).toBe('Acid · Ambient');
});
