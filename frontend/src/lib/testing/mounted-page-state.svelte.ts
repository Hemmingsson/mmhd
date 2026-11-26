import { flushSync } from 'svelte';

export const page = $state({ url: new URL('http://localhost/spotify'), data: { user: null } });

export function navigate(url: string) {
  page.url = new URL(url, 'http://localhost');
  flushSync();
}
