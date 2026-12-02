/** Real UI with controlled API latency; not production performance measurements.
 * Run against a frontend whose API answers /api/auth/me with an Admin fixture.
 * Example (frontend: MUSICHOARDER_API_URL=http://127.0.0.1:5617 bun run dev --port 5608):
 * PERF_MOCK_AUTH_PORT=5617 node src/web/artist-navigation-checks.ts http://localhost:5608 [baseline]
 * PERF_CHROMIUM overrides the executable; PERF_ARTIFACT_DIR saves screenshots.
 * PERF_PROFILE_LINKED=1 also verifies a late linked profile keeps ready releases visible.
 */
import { mkdirSync } from 'node:fs'
import { createServer } from 'node:http'
import { join } from 'node:path'
import { chromium } from 'playwright-core'

const base = process.argv[2] ?? 'http://127.0.0.1:5608'
const baseline = process.argv.includes('baseline')
// Optional fixture auth for the server-side session probe; browser API data stays intercepted.
const authServer = process.env.PERF_MOCK_AUTH_PORT ? createServer((_request, response) => {
  response.setHeader('content-type', 'application/json')
  response.end(JSON.stringify({ id: 'test', displayName: 'Test', role: 'Admin', isAdmin: true }))
}) : null
if (authServer) await new Promise<void>((resolve) => authServer.listen(Number(process.env.PERF_MOCK_AUTH_PORT), '127.0.0.1', resolve))
const browser = await chromium.launch({ headless: true, executablePath: process.env.PERF_CHROMIUM })
const results: Record<string, number>[] = []
const pause = (ms: number) => new Promise((resolve) => setTimeout(resolve, ms))
const song = { id: 1, fileName: 'One.flac', sourcePath: '/test/One.flac', title: 'One', artist: 'Abel', albumArtist: 'Abel', album: 'One', isBuilt: true, fileSizeBytes: 1, durationSeconds: 180, playCount: 0, enrichmentStatus: 'Matched', libraryBuildStatus: 'Done', genre: 'Pop', trackNumber: 1 }
const album = { key: 'Abel/One', folderKeys: ['Abel/One'], nameKey: 'abel::one', durationSeconds: 180, byteSize: 1, genre: null, label: null, artist: 'Abel', title: 'One', year: 2026, trackCount: 1, trackIds: [1], coverSongId: null, playCount: 0, totalDurationSeconds: 180 }
try {
  if (process.argv.includes('catalog')) {
    const context = await browser.newContext({ viewport: { width: 1280, height: 900 } })
    await context.addCookies([{ name: 'mh_session', value: 'fixture', url: base }])
    const page = await context.newPage()
    page.setDefaultTimeout(30_000)
    page.on('pageerror', error => console.error(error.message))
    const writes: string[] = []
    const card = { id: 1, discogsId: 101, name: 'Basic Channel', releaseCount: 2, ownedReleaseCount: 1 }
    const detail = { ...card, aliases: [{ artist: { id: 2, discogsId: 102, name: 'BC' }, kind: 'alias' }],
      members: [], groups: [], images: [], topStyles: [], libraryArtistNames: [], urls: [], nameVariations: [],
      ownership: { ownedReleases: 1 }, discographyTotal: 3 }
    await page.route('**/api/mh/**', async route => {
      const path = new URL(route.request().url()).pathname.replace('/api/mh', '')
      if (route.request().method() !== 'GET') writes.push(path)
      let data: unknown = {}
      if (path === '/songs') data = { songs: [], grantors: [] }
      if (path === '/api/albums') data = { albums: [] }
      if (path.includes('playlists')) data = []
      if (path === '/api/auth/me') data = { id: 'test', role: 'Admin', isAdmin: true }
      if (path === '/api/catalog/facets') data = { styles: [], formats: [], countries: [] }
      if (path === '/api/catalog/artists') data = { items: [card], total: 1, page: 1, pageSize: 50 }
      if (path.startsWith('/api/catalog/artists/')) {
        const alias = path.endsWith('/2')
        data = { ...detail, name: alias ? 'BC' : card.name, aliases: alias ? [] : detail.aliases, discography: [
          { kind: 'release', discogsId: 301, releaseId: 31, title: alias ? 'Alias cut' : 'Lyot', owned: true, role: alias ? 'Producer' : 'Main' },
          { kind: 'master', discogsId: 401, masterId: 41, title: alias ? 'Alias dub' : 'Quadrant', owned: false, role: 'Remix' },
          { kind: 'master', discogsId: 401, masterId: 41, title: alias ? 'Alias dub' : 'Quadrant', owned: false, role: 'Writing' }
        ] }
      }
      await route.fulfill({ json: data })
    })
    await page.goto(base + '/catalog?tab=artists')
    await page.getByRole('link', { name: /Basic Channel/ }).click()
    const rows = page.locator('section[aria-labelledby="artist-discography"] li')
    await rows.nth(2).waitFor()
    if (process.env.PERF_ARTIFACT_DIR) await page.screenshot({ path: join(process.env.PERF_ARTIFACT_DIR, 'discography.png') })
    if (!(await rows.first().innerText()).includes('Owned') || !(await rows.nth(1).innerText()).includes('Catalog only')) throw Error('Missing row ownership label')
    await page.getByRole('button', { name: 'Main', exact: true }).click()
    if (await rows.count() !== 1 || await rows.first().locator('a').getAttribute('href') !== '/catalog/releases/31') throw Error('Wrong release filter')
    await page.getByRole('link', { name: 'BC', exact: true }).click()
    await page.getByRole('heading', { name: 'BC', exact: true }).waitFor()
    await rows.nth(2).waitFor()
    await page.getByRole('button', { name: 'Remix', exact: true }).click()
    if (await rows.count() !== 1 || !(await rows.innerText()).includes('Alias dub') || await rows.locator('a').getAttribute('href') !== '/catalog/masters/41') throw Error('Wrong alias credits')
    if (writes.some(path => /catalog|songs|wishlist/.test(path))) throw Error('Browsing issued a write: ' + writes.join(', '))
    if (process.env.PERF_ARTIFACT_DIR) await page.screenshot({ path: join(process.env.PERF_ARTIFACT_DIR, 'alias.png') })
    console.log('PASS catalog entry, row labels, alias filter reset, release and master links')
    await context.close()
  } else for (let run = 0; run < Number(process.env.PERF_RUNS ?? 3); run++) {
    const context = await browser.newContext({ viewport: { width: 1280, height: 900 } })
    await context.addCookies([{ name: 'mh_session', value: 'fixture', url: base }])
    const page = await context.newPage()
    const errors: string[] = []
    page.on('pageerror', (err) => errors.push(err.message))
    let releaseDetail!: () => void
    let releaseGrade!: () => void
    const detailGate = new Promise<void>((resolve) => { releaseDetail = resolve })
    const gradeGate = new Promise<void>((resolve) => { releaseGrade = resolve })
    let songsReturned = 0
    let albumsReturned = 0
    await page.route('**/api/mh/**', async (route) => {
      const url = new URL(route.request().url())
      const path = url.pathname.replace('/api/mh', '')
      let data: unknown = {}
      if (path === '/songs/1/enrichment-detail') { await detailGate; data = { id: 1, fileName: 'One.flac', sourcePath: '', enrichmentStatus: 'Matched', originalMetadataCaptured: false, source: null, current: { title: 'One' }, diff: [], providerAttempts: [], changeLog: [] } }
      else if (path === '/api/quality/songs/1') { await gradeGate; data = { graded: false } }
      else if (path === '/api/soulseek/status') data = { configured: true }
      else if (path === '/stats') data = { tracks: { total: 1234 }, storage: { totalBytes: 123456 } }
      else if (path === '/api/quality/overview') data = { library: { averageScore: 8, graded: 1 }, aiFlaggedCount: 0, worstOffenders: [], directories: [] }
      else if (path.includes('/editions')) data = { items: [], total: 0, page: 1, totalPages: 1 }
      else if (path === '/api/duplicates') data = { duplicateGroups: [] }
      else if (path === '/songs') { await pause(200); data = { songs: [song], grantors: [] }; songsReturned = Date.now() }
      else if (path === '/api/albums') { await pause(url.searchParams.has('artist') ? 50 : 1500); data = { albums: [album] }; if (!url.searchParams.has('artist')) albumsReturned = Date.now() }
      else if (path === '/api/artists/following') data = { follows: [], recent: [], monitorEnabled: true, downloadsEnabled: true }
      else if (path === '/api/artists/suggestions') { await pause(1500); data = { suggestions: [] } }
      else if (path === '/api/artists/discography') { await pause(50); data = { artist: url.searchParams.get('artist'), catalog: { status: 'not-found', deezerArtistId: null }, follow: null, candidates: [], releases: [], releasesUnavailable: false, downloadsEnabled: true } }
      else if (path === '/api/catalog/library-profile') { await pause(1500); data = process.env.PERF_PROFILE_LINKED ? { discogsId: 123, aliases: [], groups: [], variations: [], links: [] } : null }
      else if (path === '/api/auth/me') data = { id: 'test', role: 'Admin', isAdmin: true, displayName: 'Test' }
      else if (/progress|events|stream/.test(path)) return route.abort()
      else if (/playlists|following|suggestions/.test(path)) data = []
      await route.fulfill({ contentType: 'application/json', body: JSON.stringify(data) })
    })
    await page.goto(`${base}/tracks`)
    const artists = page.locator('a[href="/artists"]').first()
    await artists.waitFor({ state: 'visible', timeout: 120_000 })
    const click = Date.now()
    await artists.click()
    await page.getByRole('heading', { name: 'Artists', exact: true }).waitFor()
    const identityMs = Date.now() - click
    const artist = page.locator('[data-mh-content] a[href*="artist=Abel"]').first()
    await artist.waitFor({ state: 'visible' })
    const gridMs = Date.now() - songsReturned
    const gridClickMs = Date.now() - click
    const gridBeforeAlbums = albumsReturned === 0
    if (run === 0 && process.env.PERF_ARTIFACT_DIR) {
      mkdirSync(process.env.PERF_ARTIFACT_DIR, { recursive: true })
      await page.screenshot({ path: join(process.env.PERF_ARTIFACT_DIR, 'artists.png') })
    }
    const detailClick = Date.now()
    await artist.click()
    await page.getByRole('heading', { name: 'Abel', exact: true }).last().waitFor()
    const artistIdentityMs = Date.now() - detailClick
    await page.getByText('No catalog artist goes by this name', { exact: false }).waitFor({ state: 'visible' })
    const discographyMs = Date.now() - detailClick
    if (process.env.PERF_PROFILE_LINKED) {
      await pause(1600)
      if (!await page.getByText('No catalog artist goes by this name', { exact: false }).isVisible()) throw new Error('Ready discography disappeared after linked profile settled')
    }
    results.push({ identityMs, gridMs, gridClickMs, artistIdentityMs, discographyMs, gridBeforeAlbums: Number(gridBeforeAlbums) })
    if (run === 0 && process.env.PERF_ARTIFACT_DIR) await page.screenshot({ path: join(process.env.PERF_ARTIFACT_DIR, 'artist.png') })
    if (!baseline && !process.env.PERF_PROFILE_LINKED && !gridBeforeAlbums) throw new Error('Artists waited for albums')
    if (!baseline && discographyMs >= 1200) throw new Error('Discography waited for profile')
    if (errors.length) throw new Error(errors.join('\n'))
    if (!baseline && run === 0 && !process.env.PERF_ARTISTS_ONLY) {
      const follow = async (path: string) => {
        await page.evaluate((href) => { const a = document.createElement('a'); a.id = 'test-navigation'; a.href = href; a.textContent = 'Test navigation'; a.style.cssText = 'position:fixed;top:50%;left:50%;z-index:99999;background:white;color:black;padding:10px'; document.body.appendChild(a) }, path)
        await page.locator('#test-navigation').click()
        await page.evaluate(() => document.querySelector('#test-navigation')?.remove())
      }
      console.error('CHECK timeline')
      await follow('/track/1')
      await page.getByRole('heading', { name: 'One', exact: true }).waitFor({ timeout: 5000 }).catch(async (error) => { console.error(await page.locator('body').innerText()); throw error })
      await page.getByText('Loading providers…', { exact: true }).waitFor()
      await page.getByRole('button', { name: 'More', exact: true }).click()
      const upgrade = page.getByRole('menuitem', { name: 'Find better quality', exact: true })
      await upgrade.waitFor()
      if (await upgrade.getAttribute('aria-disabled') !== 'true') throw new Error('Upgrade enabled before detail establishes current upgrade')
      await page.keyboard.press('Escape')
      if (process.env.PERF_ARTIFACT_DIR) await page.screenshot({ path: join(process.env.PERF_ARTIFACT_DIR, 'timeline-pending.png') })
      console.error('PASS timeline cached hero before held detail/grade; upgrade disabled while detail pending')
    }
    releaseDetail(); releaseGrade()
    await context.close()
  }
  console.log(JSON.stringify({ mode: baseline ? 'baseline' : 'candidate', delayMs: { songs: 200, albums: 1500, discography: 50, profile: 1500 }, results }, null, 2))
} finally { await browser.close(); authServer?.close() }
