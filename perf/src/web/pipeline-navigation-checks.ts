/** Assembled Pipeline acceptance with controlled API responses, not production latency.
 * Run after frontend build: node src/web/pipeline-navigation-checks.ts
 * Owns isolated frontend/auth servers; PERF_PIPELINE_PORT/PERF_PIPELINE_AUTH_PORT override ports.
 * --broken-overview reproduces the earlier incomplete fixture's handled 500.
 */
import { spawn } from 'node:child_process'
import { mkdirSync, writeFileSync } from 'node:fs'
import { createServer } from 'node:http'
import { resolve } from 'node:path'
import { chromium } from 'playwright-core'
// Fixtures mirror api-client contracts; keep this Node probe independent of the Svelte TS graph.
const port = Number(process.env.PERF_PIPELINE_PORT ?? 5628)
const authPort = Number(process.env.PERF_PIPELINE_AUTH_PORT ?? 5627)
const base = `http://127.0.0.1:${port}`
const artifact = resolve(process.env.PERF_ARTIFACT_DIR ?? '../.atelier/tasks/yqa383bp/browser')
mkdirSync(artifact, { recursive: true })
const user = { id: 'fixture', displayName: 'Test', role: 'Admin', isAdmin: true }
const stats = { tracks: { total: 1234, deleted: 0 }, storage: { totalBytes: 123456, totalGiB: 0.0001 } }
const overview = { sourcePath: '/fixture/source', destinationPath: '/fixture/library', job: { status: 'completed', startedAt: '2026-01-01T00:00:00Z', tracksDiscovered: 1, tracksProcessed: 1, tracksFingerprinted: 1, tracksEnriched: 1, tracksBuildEligible: 1, tracksCopied: 1, tracksReview: 0, tracksFailed: 0 }, recentActivity: [] }
const quality = { gradeableTotal: 1, coverage: 1, library: { graded: 1, averageScore: 8, verdicts: { excellent: 0, good: 1, questionable: 0, wrong: 0, ungradeable: 0 }, topIssues: [] }, flaggedCount: 0, silentFailureCount: 0, verifiedCleanCount: 0, outdatedCount: 0, aiFlaggedCount: 0, worstOffenders: [], directories: [] }
const qualityProgress = { active: false, aiGradingConfigured: true, aiGradingEnabled: true }
const duplicates = { totalDuplicates: 0, groups: 0, duplicateGroups: [] }
const pause = (ms: number) => new Promise((done) => setTimeout(done, ms))
const diagnostics: string[] = []
const auth = createServer((_request, response) => { response.setHeader('content-type', 'application/json'); response.end(JSON.stringify(user)) })
await new Promise<void>((done) => auth.listen(authPort, '127.0.0.1', done))
const server = spawn(process.execPath, ['build/index.js'], { cwd: resolve('../frontend'), env: { ...process.env, HOST: '127.0.0.1', PORT: String(port), ORIGIN: base, MUSICHOARDER_API_URL: `http://127.0.0.1:${authPort}` }, stdio: ['ignore', 'pipe', 'pipe'] })
server.stdout.on('data', (data) => diagnostics.push(`server: ${data}`))
server.stderr.on('data', (data) => diagnostics.push(`server stderr: ${data}`))
let releaseQuality!: () => void
const gate = new Promise<void>((done) => { releaseQuality = done })
const browser = await chromium.launch({ headless: true, executablePath: process.env.PERF_CHROMIUM ?? '/Applications/Google Chrome.app/Contents/MacOS/Google Chrome' })
try {
  for (let attempt = 0; attempt < 100; attempt++) { try { await fetch(base); break } catch { await pause(50) } }
  const context = await browser.newContext({ viewport: { width: 1440, height: 1100 } })
  await context.addCookies([{ name: 'mh_session', value: 'fixture', url: base }])
  const page = await context.newPage()
  const errors: string[] = []
  page.on('pageerror', (error) => { errors.push(error.message); diagnostics.push(`pageerror: ${error.stack}`) })
  page.on('console', (message) => { if (message.type() === 'error') diagnostics.push(`console: ${message.text()}`) })
  let qualityStarted = false
  let qualityReleased = false
  let statsReturned = 0
  await page.route('**/api/mh/**', async (route) => {
    const path = new URL(route.request().url()).pathname.replace('/api/mh', '')
    diagnostics.push(`request: ${path}`)
    let data: unknown
    if (path === '/stats') { data = stats; statsReturned = Date.now() }
    else if (path === '/overview') data = process.argv.includes('--broken-overview') ? {} : overview
    else if (path === '/api/quality/overview') { qualityStarted = true; await gate; data = quality }
    else if (path === '/api/quality/progress') { await gate; data = qualityProgress }
    else if (path === '/api/library/duplicates') data = duplicates
    else if (path === '/songs') data = { songs: [], grantors: [] }
    else if (path === '/api/albums') data = { albums: [] }
    else if (path === '/api/auth/me') data = user
    else if (path === '/api/background-work') data = { generatedAtUtc: '2026-01-01T00:00:00Z', jobs: [] }
    else if (path === '/api/inbox/counts') data = { dupes: 0, ai: 0 }
    else return route.fulfill({ status: 503, contentType: 'application/json', body: '{"error":"Unneeded fixture endpoint"}' })
    await route.fulfill({ contentType: 'application/json', body: JSON.stringify(data) }).catch((error) => diagnostics.push(`closed request ${path}: ${error}`))
  })
  const started = Date.now()
  await page.goto(`${base}/pipeline`)
  await page.getByText('1,234', { exact: true }).first().waitFor({ state: 'visible', timeout: 10000 })
  if (!qualityStarted || qualityReleased) throw new Error('Stats check did not run while quality was held')
  const readyMs = Date.now() - started
  const publicationToReadbackMs = Date.now() - statsReturned
  await page.getByRole('heading', { name: 'Pipeline', exact: true }).waitFor()
  const pending = await page.locator('body').innerText()
  if (pending.includes('Internal Error')) throw new Error('Application rendered an error boundary')
  await page.screenshot({ path: resolve(artifact, 'pipeline-quality-pending.png'), fullPage: true })
  writeFileSync(resolve(artifact, 'pipeline-quality-pending.txt'), pending)
  qualityReleased = true
  releaseQuality()
  await page.getByText('8.0', { exact: true }).first().waitFor({ state: 'visible' })
  await page.getByText('1,234', { exact: true }).first().waitFor({ state: 'visible' })
  await page.screenshot({ path: resolve(artifact, 'pipeline-quality-ready.png'), fullPage: true })
  writeFileSync(resolve(artifact, 'pipeline-quality-ready.txt'), await page.locator('body').innerText())
  if (errors.length) throw new Error(errors.join('\n'))
  console.log(JSON.stringify({ result: 'PASS', url: page.url(), title: await page.title(), statsVisibleWhileQualityHeld: true, qualityVisibleAfterRelease: true, pageErrors: errors, readyMs, publicationToReadbackMs, artifacts: artifact }, null, 2))
} catch (error) { diagnostics.push(`failure: ${error}`); throw error }
finally {
  releaseQuality()
  await browser.close()
  server.kill('SIGTERM')
  await new Promise<void>((done) => { if (server.exitCode !== null) done(); else server.once('exit', () => done()) })
  await new Promise<void>((done) => auth.close(() => done()))
  writeFileSync(resolve(artifact, 'diagnostics.txt'), diagnostics.join('\n'))
}
