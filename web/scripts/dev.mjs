// `npm run dev` = start EVERYTHING for development: the .NET API (port 5080) and the website (port 5173).
// Anything already running is reused (e.g. the API started from Rider). Ctrl+C stops what this script started.
import { spawn, spawnSync } from 'node:child_process'
import { existsSync, readFileSync } from 'node:fs'
import net from 'node:net'
import os from 'node:os'
import path from 'node:path'
import { fileURLToPath } from 'node:url'

const web = path.dirname(path.dirname(fileURLToPath(import.meta.url)))
const api = path.resolve(web, '../src/Prs.Api')
const children = []
const log = (m) => console.log(`\x1b[36m[prs]\x1b[0m ${m}`)

const portBusy = (port) => new Promise((res) => {
  const s = net.connect({ port, host: '127.0.0.1' }, () => { s.end(); res(true) })
  s.on('error', () => res(false))
})
const waitFor = async (url, seconds) => {
  for (let i = 0; i < seconds; i++) { try { if ((await fetch(url)).ok) return true } catch { /* not yet */ } await new Promise((r) => setTimeout(r, 1000)) }
  return false
}
const findDotnet = () => {
  const candidates = [process.env.DOTNET, path.join(os.homedir(), 'dotnet/dotnet'), path.join(os.homedir(), '.dotnet/dotnet'), '/usr/share/dotnet/dotnet', '/usr/lib/dotnet/dotnet']
  for (const c of candidates) if (c && existsSync(c)) return c
  return spawnSync('dotnet', ['--version']).status === 0 ? 'dotnet' : null
}
const run = (cmd, args, opts) => { const p = spawn(cmd, args, { stdio: 'inherit', ...opts }); children.push(p); return p }

// ---------- Database ----------
// ../.env.local (not shared, not zipped) switches the API to another database, e.g. Supabase:
//   Database__Provider=postgres
//   ConnectionStrings__Prs=postgresql://postgres.<project>:<password>@<host>.pooler.supabase.com:5432/postgres
const envFile = path.resolve(web, '../.env.local')
const extraEnv = {}
if (existsSync(envFile)) {
  for (const line of readFileSync(envFile, 'utf8').split(/\r?\n/)) {
    const m = line.match(/^\s*([A-Za-z_][A-Za-z0-9_]*)\s*=\s*(.*?)\s*$/)
    if (m && !line.trim().startsWith('#')) extraEnv[m[1]] = m[2].replace(/^(['"])(.*)\1$/, '$2')
  }
}
const pg = (extraEnv.Database__Provider ?? process.env.Database__Provider) === 'postgres'
if (pg) log('Database: PostgreSQL from .env.local (e.g. Supabase).')
else if (!(await portBusy(3306))) log('MySQL is not running on 127.0.0.1:3306. Start it with:  sudo systemctl start mysql')

// ---------- API ----------
if (await portBusy(5080)) log('API already running on http://127.0.0.1:5080, reusing it.')
else {
  const dotnet = findDotnet()
  if (dotnet) {
    log(`Starting the API with ${dotnet} ...`)
    run(dotnet, ['run', '--project', api, '--launch-profile', 'PRS (API only)'], { env: { ...process.env, ...extraEnv } })
  } else if (spawnSync('docker', ['inspect', 'prs-api-dev']).status === 0) {
    log('No .NET SDK found, starting the API container (prs-api-dev) ...')
    spawnSync('docker', ['start', 'prs-api-dev'], { stdio: 'inherit' })
  } else {
    log('No .NET SDK and no API container found. Install the .NET SDK or start the API from Rider.')
  }
  log((await waitFor('http://127.0.0.1:5080/api/health', 180)) ? 'API is up.' : 'API did not answer yet; the website will retry.')
}

// ---------- Website ----------
if (await portBusy(5173)) log('Website already running on http://127.0.0.1:5173, reusing it.')
// Windows: Node only runs .cmd files through a shell (otherwise spawn fails with EINVAL).
else run(process.platform === 'win32' ? 'npx.cmd' : 'npx', ['vite', '--port', '5173', '--strictPort', '--host', '127.0.0.1'], { cwd: web, shell: process.platform === 'win32' })

log('Open http://127.0.0.1:5173  (or http://127.0.0.1:5080, which sends you there).  Ctrl+C to stop.')
const stop = () => { for (const c of children) try { c.kill('SIGINT') } catch { /* ignore */ } process.exit(0) }
process.on('SIGINT', stop); process.on('SIGTERM', stop)
if (children.length === 0) log('Nothing new to start: both were already running.')
await new Promise(() => {})
