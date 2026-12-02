/**
 * ReleaseLinksOpenCatalog + BrowsingKeepsLibraryReadOnly on desktop (1280×900).
 * Run: CATALOG_PROOF_SESSION=<mh_session cookie> node perf/src/web/catalog-navigation-checks.ts http://127.0.0.1:49413
 */
import { mkdirSync } from 'node:fs';
import { join } from 'node:path';
import { chromium } from 'playwright-core';

const base = process.argv[2] ?? 'http://127.0.0.1:49413';
const session = process.env.CATALOG_PROOF_SESSION;
if (!session) throw new Error('Set CATALOG_PROOF_SESSION to an owner mh_session cookie value');

const api = process.env.CATALOG_PROOF_API ?? process.env.MUSICHOARDER_API_URL ?? 'http://127.0.0.1:49411';
const headers = { Cookie: `mh_session=${session}` };
const artifact = process.env.PERF_ARTIFACT_DIR ?? join(process.cwd(), '.atelier/tasks/r3oxrgxo/browser');
mkdirSync(artifact, { recursive: true });

async function apiJson(path: string) {
  const res = await fetch(`${api}${path}`, { headers });
  if (!res.ok) throw new Error(`${path} → ${res.status}`);
  return res.json();
}

const catalog = await apiJson('/api/catalog/releases?q=Search&pageSize=20');
const partial = catalog.items.find((r: { owned: boolean; title: string }) => r.owned && r.title === 'Search Edition 3');
const catalogOnly =
  catalog.items.find((r: { owned: boolean; title: string }) => !r.owned && r.title === 'Search Edition 1') ??
  catalog.items.find((r: { owned: boolean }) => !r.owned);
if (!partial || !catalogOnly) throw new Error('Harness releases missing for navigation proof');

const songsBefore = (await apiJson('/songs')).songs?.length ?? 0;
const wishlistBefore = ((await apiJson('/api/wishlist').catch(() => [])) as unknown[]).length;

const browser = await chromium.launch({
  headless: true,
  executablePath: process.env.PERF_CHROMIUM ?? '/Applications/Google Chrome.app/Contents/MacOS/Google Chrome'
});
const writes: string[] = [];

try {
  const context = await browser.newContext({ viewport: { width: 1280, height: 900 } });
  await context.addCookies([{ name: 'mh_session', value: session, url: base }]);
  const page = await context.newPage();
  page.setDefaultTimeout(45_000);
  page.on('request', (req) => {
    const path = new URL(req.url()).pathname.replace('/api/mh', '');
    if (req.method() !== 'GET' && /catalog|songs|wishlist/.test(path)) writes.push(`${req.method()} ${path}`);
  });

  await page.goto(`${base}/catalog/releases/${partial.id}`);
  await page.getByRole('heading', { name: partial.title }).waitFor();
  if (!(await page.getByText('Owned').or(page.getByText('Partial')).first().isVisible())) {
    throw new Error('Owned/partial status missing on release page');
  }

  await page.getByRole('link', { name: 'Navigation Artist' }).first().click();
  await page.waitForURL('**/catalog/artists/**');
  await page.getByLabel(/^Back to/).click();
  await page.waitForURL(`**/catalog/releases/${partial.id}`);

  await page.getByRole('link', { name: 'Navigation Label' }).click();
  await page.waitForURL('**/catalog/labels/**');
  await page.getByLabel(/^Back to/).click();
  await page.waitForURL(`**/catalog/releases/${partial.id}`);

  await page.getByRole('link', { name: 'Electronic' }).click();
  await page.waitForURL('**/catalog?**');
  await page.goBack();
  await page.waitForURL(`**/catalog/releases/${partial.id}`);

  await page.goto(`${base}/catalog/releases/${catalogOnly.id}`);
  await page.getByRole('heading', { name: catalogOnly.title }).waitFor();
  if (await page.getByText('Owned').isVisible()) {
    throw new Error('Catalog-only release should not show Owned');
  }
  if (!(await page.getByText('Catalog only').isVisible())) {
    throw new Error('Catalog-only release should show Catalog only status');
  }

  const artist = await apiJson(
    `/api/catalog/library-artist?name=${encodeURIComponent('Navigation Artist')}`
  );
  await page.goto(`${base}/catalog/artists/${artist.id}`);
  const main = page.getByRole('button', { name: 'Main', exact: true });
  if (await main.isVisible()) {
    await main.click();
    if ((await page.locator('section[aria-labelledby="artist-discography"] li').count()) < 1) {
      throw new Error('Role filter left no discography rows');
    }
  }

  const songsAfter = (await apiJson('/songs')).songs?.length ?? 0;
  const wishlistAfter = ((await apiJson('/api/wishlist').catch(() => [])) as unknown[]).length;
  if (writes.length) throw new Error(`Browsing issued a write: ${writes.join(', ')}`);
  if (songsAfter !== songsBefore) throw new Error(`Song count changed ${songsBefore} → ${songsAfter}`);
  if (wishlistAfter !== wishlistBefore) {
    throw new Error(`Wishlist count changed ${wishlistBefore} → ${wishlistAfter}`);
  }

  await page.screenshot({ path: join(artifact, 'catalog-navigation.png') });
  console.log(
    'PASS ReleaseLinksOpenCatalog (artist/label/genre + back), BrowsingKeepsLibraryReadOnly, ownership labels'
  );
  await context.close();
} finally {
  await browser.close();
}