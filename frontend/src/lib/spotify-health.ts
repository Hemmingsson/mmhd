import type { SpotifyStatusResponse } from '#lib/api-client.ts';

export type SpotifyCooldownReason = NonNullable<SpotifyStatusResponse['coordinator']>['reason'];

export function spotifyIsCoolingDown(status: SpotifyStatusResponse | null): boolean {
  return status?.coordinator?.isCoolingDown === true;
}

export function spotifyShouldShowHealthNotice(status: SpotifyStatusResponse | null): boolean {
  return (
    spotifyIsCoolingDown(status) ||
    status?.tokenExpired === true ||
    (status?.collectionReads?.deferredReads ?? 0) > 0
  );
}

export function spotifyTokenMessage(): string {
  return 'The Spotify access token has expired and will be refreshed on the next request if possible. This is separate from API quota limits.';
}

export function spotifyCooldownMessage(reason: SpotifyCooldownReason | undefined): string {
  switch (reason) {
    case 'quota_exceeded':
      return 'Spotify has temporarily limited this app’s API quota. Reconnecting will not help.';
    case 'rate_limited':
      return 'Spotify asked this app to slow down. Requests will resume automatically after the retry time.';
    default:
      return 'Spotify requests are temporarily paused. They will resume automatically after the retry time.';
  }
}

export function formatSpotifyRetryTime(value: string | null | undefined): string | null {
  if (!value) return null;
  const date = new Date(value);
  return Number.isNaN(date.getTime())
    ? null
    : new Intl.DateTimeFormat(undefined, { dateStyle: 'medium', timeStyle: 'short' }).format(date);
}
