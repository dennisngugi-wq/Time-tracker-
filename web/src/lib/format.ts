export const fmtHours = (h: number | null | undefined, digits = 1) =>
  h == null ? '—' : `${h.toLocaleString(undefined, { maximumFractionDigits: digits, minimumFractionDigits: 0 })} h`

export const fmtMinutes = (m: number) => {
  const h = Math.floor(m / 60)
  const mm = m % 60
  return h ? `${h}h ${mm.toString().padStart(2, '0')}m` : `${mm}m`
}

export const fmtNum = (n: number | null | undefined, digits = 2) =>
  n == null ? '—' : n.toLocaleString(undefined, { maximumFractionDigits: digits })

export const fmtPct = (n: number | null | undefined) => (n == null ? '—' : `${Math.round(n)}%`)

export const fmtTime = (t: string) => t.slice(0, 5)

export function fmtDate(d: string, opts: Intl.DateTimeFormatOptions = { day: '2-digit', month: 'short', year: 'numeric' }) {
  const [y, m, day] = d.slice(0, 10).split('-').map(Number)
  return new Date(y, m - 1, day).toLocaleDateString('en-GB', opts)
}

export const fmtDateTime = (iso: string) =>
  new Date(iso).toLocaleString('en-GB', { day: '2-digit', month: 'short', hour: '2-digit', minute: '2-digit' })

export function isoDate(d: Date) {
  const p = (n: number) => n.toString().padStart(2, '0')
  return `${d.getFullYear()}-${p(d.getMonth() + 1)}-${p(d.getDate())}`
}

export const today = () => isoDate(new Date())
export const daysAgo = (n: number) => {
  const d = new Date()
  d.setDate(d.getDate() - n)
  return isoDate(d)
}

export function startOfMonth() {
  const d = new Date()
  return isoDate(new Date(d.getFullYear(), d.getMonth(), 1))
}

/** Minutes between HH:mm values; end before start = crosses midnight (same rule as the server). */
export function durationMinutes(start: string, end: string) {
  if (!start || !end) return 0
  const [sh, sm] = start.split(':').map(Number)
  const [eh, em] = end.split(':').map(Number)
  let m = eh * 60 + em - (sh * 60 + sm)
  if (m <= 0) m += 24 * 60
  return m
}

export const pctTone = (p: number | null | undefined, threshold = 90) =>
  p == null ? 'slate' : p >= 100 ? 'green' : p >= threshold ? 'amber' : 'red'

/** Friendly short name for messages: first name only ("Abdallah Abdulhamid Mohammed" -> "Abdallah"). */
export const firstName = (full?: string | null) => (full ?? '').trim().split(/\s+/)[0] || ''
