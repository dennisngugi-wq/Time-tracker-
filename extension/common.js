// Shared by the toolbar badge (background.js) and the popup.
export const DEFAULTS = { api: 'http://127.0.0.1:5080', web: 'http://127.0.0.1:5173' }

export async function settings() {
  const s = await chrome.storage.sync.get(DEFAULTS)
  return { api: String(s.api).replace(/\/+$/, ''), web: String(s.web).replace(/\/+$/, '') }
}

/** Calls the PRS API with the person's website session (cookie). Returns { status, data }. */
export async function call(method, path) {
  const { api } = await settings()
  try {
    const res = await fetch(api + path, { method, credentials: 'include', headers: { 'X-Time-Zone': Intl.DateTimeFormat().resolvedOptions().timeZone, ...(method === 'POST' ? { 'Content-Type': 'application/json' } : {}) }, body: method === 'POST' ? '{}' : undefined })
    const data = res.ok && res.status !== 204 ? await res.json().catch(() => null) : null
    return { status: res.status, data }
  } catch {
    return { status: 0, data: null } // server not reachable
  }
}

/** Seconds counted today: exactly now - countingFrom while running (the same rule as the website and the desktop app). */
export function secondsNow(t) {
  if (!t) return 0
  const sameDay = new Date().toDateString() === new Date(t.serverUtc).toDateString()
  if (!sameDay) return 0
  return t.running && t.countingFromUtc ? Math.max(0, Math.floor((Date.now() - new Date(t.countingFromUtc).getTime()) / 1000)) : t.secondsToday
}

export const clock = (s) => `${Math.floor(s / 3600)}:${String(Math.floor((s % 3600) / 60)).padStart(2, '0')}:${String(s % 60).padStart(2, '0')}`
