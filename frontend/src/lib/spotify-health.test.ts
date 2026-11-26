import { describe, expect, it } from 'vitest';
import {
  formatSpotifyRetryTime,
  spotifyCooldownMessage,
  spotifyIsCoolingDown,
  spotifyShouldShowHealthNotice,
  spotifyTokenMessage
} from '#lib/spotify-health.ts';
import type { SpotifyStatusResponse } from '#lib/api-client.ts';

describe('Spotify health status', () => {
  it('pauses collection reads only while the server reports an active cooldown', () => {
    const cooling: SpotifyStatusResponse = {
      connected: true,
      hasCredentials: true,
      tokenExpired: false,
      coordinator: {
        isCoolingDown: true,
        cooldownUntil: '2026-11-26T13:00:00Z',
        reason: 'rate_limited',
        queuedPermits: 2,
        inFlight: 1
      }
    };

    expect(spotifyIsCoolingDown(cooling)).toBe(true);
    expect(
      spotifyIsCoolingDown({
        ...cooling,
        coordinator: { ...cooling.coordinator!, isCoolingDown: false }
      })
    ).toBe(false);
    expect(spotifyIsCoolingDown(null)).toBe(false);
    expect(spotifyShouldShowHealthNotice(cooling)).toBe(true);
    expect(
      spotifyShouldShowHealthNotice({
        ...cooling,
        coordinator: { ...cooling.coordinator!, isCoolingDown: false },
        collectionReads: { deferredReads: 1, nextEligibleAt: '2026-11-26T13:00:00Z' }
      })
    ).toBe(true);
    expect(
      spotifyShouldShowHealthNotice({
        ...cooling,
        coordinator: { ...cooling.coordinator!, isCoolingDown: false },
        collectionReads: { deferredReads: 0, nextEligibleAt: null }
      })
    ).toBe(false);
    expect(
      spotifyShouldShowHealthNotice({
        ...cooling,
        tokenExpired: true,
        coordinator: { ...cooling.coordinator!, isCoolingDown: false }
      })
    ).toBe(true);
    expect(spotifyTokenMessage()).toContain('separate from API quota');
  });

  it('explains quota without asking the user to reconnect and has a safe unknown fallback', () => {
    expect(spotifyCooldownMessage('quota_exceeded')).toContain('Reconnecting will not help');
    expect(spotifyCooldownMessage('unknown')).toContain('temporarily paused');
  });

  it('formats valid retry dates locally and ignores absent or invalid dates', () => {
    expect(formatSpotifyRetryTime('2026-11-26T13:00:00Z')).toBeTruthy();
    expect(formatSpotifyRetryTime(null)).toBeNull();
    expect(formatSpotifyRetryTime('not-a-date')).toBeNull();
  });
});
