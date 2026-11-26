import { resolve } from 'node:path';
import { svelte } from '@sveltejs/vite-plugin-svelte';
import { defineConfig } from 'vitest/config';

// Kept separate from the fast Node unit suite: these tests compile and mount real client
// components in jsdom without changing the default suite's environment or resolver.
export default defineConfig({
  plugins: [svelte()],
  resolve: {
    conditions: ['browser'],
    alias: [
      {
        find: '$app/state',
        replacement: resolve(import.meta.dirname, 'src/lib/testing/mounted-page-state.svelte.ts')
      },
      {
        find: '$app/env/public',
        replacement: resolve(import.meta.dirname, 'src/mounted-test-public-env.ts')
      },
      {
        find: '$app/env',
        replacement: resolve(import.meta.dirname, 'src/mounted-test-app-env.ts')
      },
      {
        find: '$app/navigation',
        replacement: resolve(import.meta.dirname, 'src/mounted-test-navigation.ts')
      }
    ]
  },
  test: {
    environment: 'jsdom',
    include: ['src/**/*.mounted.test.ts'],
    setupFiles: ['src/mounted-test-setup.ts'],
    isolate: true
  }
});
