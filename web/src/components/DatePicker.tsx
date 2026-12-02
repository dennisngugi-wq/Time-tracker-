import { useEffect, useRef, useState } from 'react'
import { CalendarDays, ChevronLeft, ChevronRight, Clock } from 'lucide-react'
import { clsx } from './ui'

const MONTHS = ['Jan', 'Feb', 'Mar', 'Apr', 'May', 'Jun', 'Jul', 'Aug', 'Sep', 'Oct', 'Nov', 'Dec']
const pad = (n: number) => String(n).padStart(2, '0')
const iso = (y: number, m: number, d: number) => `${y}-${pad(m + 1)}-${pad(d)}`
const todayIso = () => { const t = new Date(); return iso(t.getFullYear(), t.getMonth(), t.getDate()) }

/** Opens downward unless there is no room below (same rule as the dropdowns). */
function usePopover() {
  const [open, setOpen] = useState(false)
  const [up, setUp] = useState(false)
  const box = useRef<HTMLDivElement>(null)
  useEffect(() => {
    const h = (e: MouseEvent) => { if (box.current && !box.current.contains(e.target as Node)) setOpen(false) }
    const k = (e: KeyboardEvent) => { if (e.key === 'Escape') setOpen(false) }
    document.addEventListener('mousedown', h); document.addEventListener('keydown', k)
    return () => { document.removeEventListener('mousedown', h); document.removeEventListener('keydown', k) }
  }, [])
  const toggle = (el: HTMLElement, need = 330) => {
    const r = el.getBoundingClientRect()
    setUp(window.innerHeight - r.bottom < need && r.top > window.innerHeight - r.bottom)
    setOpen((o) => !o)
  }
  return { open, setOpen, up, box, toggle }
}

/**
 * Date picker like PMP's: ◀ month ▾ year ▾ ▶, Su–Sa grid, Now / Done. Shows dd-mm-yyyy, stores yyyy-mm-dd.
 */
export function DatePicker({ value, onChange, max, min, placeholder = 'dd-mm-yyyy', disabled, className }: {
  value: string; onChange: (v: string) => void; max?: string; min?: string; placeholder?: string; disabled?: boolean; className?: string
}) {
  const { open, setOpen, up, box, toggle } = usePopover()
  const base = value ? new Date(value + 'T00:00:00') : new Date()
  const [y, setY] = useState(base.getFullYear())
  const [m, setM] = useState(base.getMonth())
  useEffect(() => { if (open) { const b = value ? new Date(value + 'T00:00:00') : new Date(); setY(b.getFullYear()); setM(b.getMonth()) } }, [open]) // eslint-disable-line react-hooks/exhaustive-deps

  const first = new Date(y, m, 1).getDay()
  const days = new Date(y, m + 1, 0).getDate()
  const cells: (number | null)[] = [...Array(first).fill(null), ...Array.from({ length: days }, (_, i) => i + 1)]
  while (cells.length % 7) cells.push(null)
  const nowY = new Date().getFullYear()
  const years = Array.from({ length: 21 }, (_, i) => nowY - 15 + i).filter((yy) => (!max || yy <= +max.slice(0, 4)) && (!min || yy >= +min.slice(0, 4)))
  const shift = (d: number) => { const n = new Date(y, m + d, 1); setY(n.getFullYear()); setM(n.getMonth()) }
  const allowed = (v: string) => (!max || v <= max) && (!min || v >= min)
  const shown = value ? `${value.slice(8, 10)}-${value.slice(5, 7)}-${value.slice(0, 4)}` : ''
  const today = todayIso()
  const [text, setText] = useState(shown)
  useEffect(() => setText(shown), [shown])
  /** Empty field + click/open = start from today (or the latest allowed day), then the user moves from there. */
  const fillToday = () => {
    if (value || disabled) return
    const start = max && today > max ? max : min && today < min ? min : today
    onChange(start)
    setText(`${start.slice(8, 10)}-${start.slice(5, 7)}-${start.slice(0, 4)}`)
  }
  /** Accepts 25-11-2026, 25/11/2026, 25.11.26, 2026-11-25 */
  const commit = (raw: string) => {
    const t = raw.trim()
    if (!t) { if (value) onChange(''); return }
    let y: number, mo: number, d: number
    const isoM = t.match(/^(\d{4})[-/.](\d{1,2})[-/.](\d{1,2})$/)
    const dmyM = t.match(/^(\d{1,2})[-/.](\d{1,2})[-/.](\d{2,4})$/)
    if (isoM) { y = +isoM[1]; mo = +isoM[2]; d = +isoM[3] } else if (dmyM) { d = +dmyM[1]; mo = +dmyM[2]; y = +dmyM[3]; if (y < 100) y += 2000 } else { setText(shown); return }
    const dt = new Date(y, mo - 1, d)
    if (dt.getMonth() !== mo - 1) { setText(shown); return }
    const v = iso(y, mo - 1, d)
    if (!allowed(v)) { setText(shown); return }
    onChange(v)
  }

  return (
    <div ref={box} className={clsx('relative', className)}>
      <div className={clsx('input flex items-center gap-1 p-0 pl-3', open && 'border-brand-500 ring-2 ring-brand-500/20')}>
        <input disabled={disabled} value={text} placeholder={placeholder} aria-label={placeholder} inputMode="numeric"
          onFocus={(e) => { const el = e.currentTarget; if (!value) { fillToday(); setTimeout(() => el.select(), 0) } }}
          onChange={(e) => setText(e.target.value)} onBlur={() => commit(text)}
          onKeyDown={(e) => { if (e.key === 'Enter') { e.preventDefault(); commit(text) } }}
          className="min-w-0 flex-1 bg-transparent py-2 text-sm tabular-nums outline-none" />
        <button type="button" disabled={disabled} onClick={(e) => { fillToday(); toggle(e.currentTarget.parentElement as HTMLElement) }} aria-label="Open calendar" className="px-2.5 py-2 text-slate-400 hover:text-brand-600">
          <CalendarDays className="h-4 w-4" />
        </button>
      </div>
      {open && (
        <div className={clsx('absolute left-0 z-50 w-[284px] overflow-hidden rounded-lg border border-slate-200 bg-white shadow-xl dark:border-slate-700 dark:bg-slate-900', up ? 'bottom-full mb-1' : 'top-full mt-1')}>
          <div className="flex items-center gap-1 bg-brand-600 p-2">
            <button type="button" onClick={() => shift(-1)} aria-label="Previous month" className="rounded-full bg-white/90 p-1 text-brand-700 hover:bg-white"><ChevronLeft className="h-4 w-4" /></button>
            <select aria-label="Month" value={m} onChange={(e) => setM(+e.target.value)} className="flex-1 rounded border-0 bg-white py-1 pl-2 text-sm font-semibold text-slate-800">
              {MONTHS.map((n, i) => <option key={n} value={i}>{n}</option>)}
            </select>
            <select aria-label="Year" value={y} onChange={(e) => setY(+e.target.value)} className="w-20 rounded border-0 bg-white py-1 pl-2 text-sm font-semibold text-slate-800">
              {(years.includes(y) ? years : [...years, y].sort()).map((yy) => <option key={yy}>{yy}</option>)}
            </select>
            <button type="button" onClick={() => shift(1)} aria-label="Next month" className="rounded-full bg-white/90 p-1 text-brand-700 hover:bg-white"><ChevronRight className="h-4 w-4" /></button>
          </div>
          <div className="grid grid-cols-7 bg-brand-50 text-center text-xs font-bold text-slate-600 dark:bg-slate-800 dark:text-slate-300">
            {['Su', 'Mo', 'Tu', 'We', 'Th', 'Fr', 'Sa'].map((d) => <span key={d} className="py-1.5">{d}</span>)}
          </div>
          <div className="grid grid-cols-7 gap-1 p-2">
            {cells.map((d, i) => {
              if (!d) return <span key={i} />
              const v = iso(y, m, d); const ok = allowed(v)
              return (
                <button key={i} type="button" disabled={!ok} onClick={() => { onChange(v); setOpen(false) }}
                  className={clsx('rounded border py-1 text-xs tabular-nums transition',
                    v === value ? 'border-brand-600 bg-brand-600 font-bold text-white'
                      : v === today ? 'border-amber-300 bg-amber-50 font-bold text-slate-800'
                        : 'border-slate-200 bg-slate-50 text-slate-700 hover:border-brand-500 hover:bg-brand-50 dark:border-slate-700 dark:bg-slate-800 dark:text-slate-200',
                    !ok && 'cursor-not-allowed opacity-30')}>{d}</button>
              )
            })}
          </div>
          <div className="flex items-center justify-between border-t border-slate-100 px-2 py-2 dark:border-slate-800">
            <div className="flex gap-1">
              <button type="button" className="rounded border border-slate-300 px-2.5 py-1 text-xs font-semibold text-slate-600 hover:border-brand-500" disabled={!allowed(today)} onClick={() => { onChange(today); setOpen(false) }}>Now</button>
              {value && <button type="button" className="rounded px-2 py-1 text-xs text-slate-500 hover:text-accent" onClick={() => { onChange(''); setOpen(false) }}>Clear</button>}
            </div>
            <button type="button" className="rounded bg-brand-600 px-3 py-1 text-xs font-semibold text-white" onClick={() => setOpen(false)}>Done</button>
          </div>
        </div>
      )}
    </div>
  )
}

/** Turns what people type into HH:mm: "8" -> 08:00, "830" -> 08:30, "8:3" -> 08:30, "17.45" -> 17:45. */
export function normalizeTime(raw: string): string {
  const t = raw.trim().replace(/[.,h ]/g, ':')
  if (!t) return ''
  let h: number, m: number
  if (t.includes(':')) { const [a, b = '0'] = t.split(':'); h = +a; m = +(b.length === 1 ? b + '0' : b.slice(0, 2)) }
  else if (t.length <= 2) { h = +t; m = 0 }
  else { h = +t.slice(0, t.length - 2); m = +t.slice(-2) }
  if (Number.isNaN(h) || Number.isNaN(m)) return ''
  return `${pad(Math.min(23, Math.max(0, h)))}:${pad(Math.min(59, Math.max(0, m)))}`
}

/**
 * Time field like PMP's: type HH:MM directly (8, 830, 8:30 all work) or click the clock for a picker.
 * duration=true is for Break Time / Typing Practice (hours 0–12).
 */
export function TimePicker({ value, onChange, disabled, className, placeholder = 'HH:MM', duration }: {
  value: string; onChange: (v: string) => void; disabled?: boolean; className?: string; placeholder?: string; duration?: boolean
}) {
  const { open, setOpen, up, box, toggle } = usePopover()
  const [text, setText] = useState(value)
  useEffect(() => setText(value), [value])
  const [h, mm] = value ? value.split(':') : ['', '']
  const set = (hh: string, mi: string) => onChange(`${hh || (duration ? '00' : '08')}:${mi || '00'}`)
  const now = () => { const d = new Date(); onChange(`${pad(d.getHours())}:${pad(Math.floor(d.getMinutes() / 5) * 5)}`); setOpen(false) }
  const hours = duration ? Array.from({ length: 13 }, (_, i) => pad(i)) : Array.from({ length: 24 }, (_, i) => pad(i))
  return (
    <div ref={box} className={clsx('relative', className)}>
      <div className={clsx('input flex items-center gap-1 p-0 pl-3', open && 'border-brand-500 ring-2 ring-brand-500/20')}>
        <input disabled={disabled} inputMode="numeric" value={text} placeholder={placeholder} aria-label={placeholder}
          onChange={(e) => setText(e.target.value)} onBlur={() => { const v = normalizeTime(text); setText(v); if (v !== value) onChange(v) }}
          onKeyDown={(e) => { if (e.key === 'Enter') { e.preventDefault(); (e.target as HTMLInputElement).blur() } }}
          className="min-w-0 flex-1 bg-transparent py-2 text-sm tabular-nums outline-none" />
        <button type="button" disabled={disabled} onClick={(e) => toggle(e.currentTarget, 230)} aria-label="Pick a time" className="px-2.5 py-2 text-slate-400 hover:text-brand-600">
          <Clock className="h-4 w-4" />
        </button>
      </div>
      {open && (
        <div className={clsx('absolute left-0 z-50 w-[260px] overflow-hidden rounded-lg border border-slate-200 bg-white shadow-xl dark:border-slate-700 dark:bg-slate-900', up ? 'bottom-full mb-1' : 'top-full mt-1')}>
          <div className="bg-brand-600 px-3 py-2 text-sm font-bold text-white">{duration ? 'Hours' : 'Hour'}</div>
          <div className="grid grid-cols-6 gap-1 p-2">
            {hours.map((hh) => (
              <button key={hh} type="button" onClick={() => set(hh, mm)}
                className={clsx('rounded border py-1 text-xs tabular-nums', hh === h ? 'border-brand-600 bg-brand-600 font-bold text-white' : 'border-slate-200 bg-slate-50 hover:border-brand-500 dark:border-slate-700 dark:bg-slate-800')}>{hh}</button>
            ))}
          </div>
          <div className="bg-slate-50 px-3 py-1 text-xs font-bold text-slate-500 dark:bg-slate-800">Minutes</div>
          <div className="grid grid-cols-6 gap-1 p-2">
            {Array.from({ length: 12 }, (_, i) => pad(i * 5)).map((mi) => (
              <button key={mi} type="button" onClick={() => set(h, mi)}
                className={clsx('rounded border py-1 text-xs tabular-nums', mi === mm ? 'border-brand-600 bg-brand-600 font-bold text-white' : 'border-slate-200 bg-slate-50 hover:border-brand-500 dark:border-slate-700 dark:bg-slate-800')}>:{mi}</button>
            ))}
          </div>
          <div className="flex items-center justify-between border-t border-slate-100 px-2 py-2 dark:border-slate-800">
            {duration
              ? <button type="button" className="rounded px-2 py-1 text-xs text-slate-500 hover:text-accent" onClick={() => { onChange(''); setOpen(false) }}>Clear</button>
              : <button type="button" className="rounded border border-slate-300 px-2.5 py-1 text-xs font-semibold text-slate-600 hover:border-brand-500" onClick={now}>Now</button>}
            <button type="button" className="rounded bg-brand-600 px-3 py-1 text-xs font-semibold text-white" onClick={() => setOpen(false)}>Done</button>
          </div>
        </div>
      )}
    </div>
  )
}
