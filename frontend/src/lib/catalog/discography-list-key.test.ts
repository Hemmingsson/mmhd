import { describe, expect, it } from 'vitest';
import type { CatalogDiscographyItemDto } from './types.ts';
import {
  assertUniqueDiscographyListKeys,
  catalogDiscographyListKey
} from './discography-list-key.ts';

function item(overrides: Partial<CatalogDiscographyItemDto>): CatalogDiscographyItemDto {
  return {
    kind: 'master',
    masterId: 14,
    releaseId: null,
    discogsId: 100,
    title: 'Test',
    artistDisplay: null,
    year: 2000,
    role: 'Main',
    format: null,
    label: null,
    catalogNumber: null,
    thumbnailUrl: null,
    owned: false,
    ...overrides
  };
}

describe('catalogDiscographyListKey', () => {
  it('uses server listKey when present', () => {
    expect(catalogDiscographyListKey(item({ listKey: 'master:100:Main' }))).toBe('master:100:Main');
  });

  it('distinguishes two roles on the same master row id', () => {
    const main = item({ role: 'Main' });
    const remix = item({ role: 'Remix' });
    expect(catalogDiscographyListKey(main)).not.toBe(catalogDiscographyListKey(remix));
    assertUniqueDiscographyListKeys([main, remix]);
  });

  it('rejects colliding keys like master:14 without role', () => {
    const a = item({ masterId: 14, discogsId: 200, role: 'Main', listKey: undefined });
    const b = item({ masterId: 14, discogsId: 200, role: 'Remix', listKey: undefined });
    expect(() => assertUniqueDiscographyListKeys([a, { ...a, role: 'Main' }])).toThrow(/duplicate/);
    assertUniqueDiscographyListKeys([a, b]);
  });
});
