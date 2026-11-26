import { flushSync } from 'svelte';

export const page = $state({ url: new URL('http://localhost/spotify') });

export function navigate(url: string) {
  page.url = new URL(url, 'http://localhost');
  flushSync();
}
