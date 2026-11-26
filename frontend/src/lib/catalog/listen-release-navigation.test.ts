import { describe, expect, it } from 'vitest';
import { listenReleaseBackTarget, listenReleaseHref } from './listen-release-navigation.ts';

describe('Listen release navigation', () => {
  it('keeps a Discogs release identity while resolving the release route from a label', () => {
    expect(
      listenReleaseHref({ releaseId: null, discogsId: 38968949 }, '/labels?name=Studio%20Barnhus')
    ).toBe(
      '/library/releases/discogs/38968949?source=discogs&sourceId=38968949&from=%2Flabels%3Fname%3DStudio%2520Barnhus'
    );
  });

  it('opens a resolved release with its provider identity and a label back target', () => {
    expect(
      listenReleaseHref({ releaseId: 81, discogsId: 38968949 }, '/labels?name=Studio%20Barnhus')
    ).toBe(
      '/library/releases/81?source=discogs&sourceId=38968949&from=%2Flabels%3Fname%3DStudio%2520Barnhus'
    );
    expect(listenReleaseBackTarget('/labels?name=Studio%20Barnhus')).toEqual({
      label: 'Studio Barnhus',
      href: '/labels?name=Studio%20Barnhus'
    });
  });

  it('rejects external and non-Listen back targets', () => {
    expect(listenReleaseBackTarget('https://example.com/')).toEqual({
      label: 'Albums',
      href: '/library'
    });
    expect(listenReleaseBackTarget('/catalog?tab=releases')).toEqual({
      label: 'Albums',
      href: '/library'
    });
  });
});
