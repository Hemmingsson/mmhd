import type { ReadonlyURL } from '$app/state';
import type { SessionUser } from '#lib/auth/session-types.ts';
import type { NavBack } from '#lib/nav.ts';
import { tabMemory } from '#lib/stores/tab-memory.svelte.ts';

/** Desktop explicit back; phones rely on the tab stack when `undefined`. */
export function catalogToolbarBack(
  compact: boolean,
  url: ReadonlyURL,
  user: SessionUser | undefined,
  fallback: NavBack
): NavBack | undefined {
  if (compact || !user) return undefined;
  return tabMemory.backTarget(url, user) ?? fallback;
}
