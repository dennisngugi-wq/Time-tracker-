import { useEffect, useRef, useState } from 'react'
import { Link } from 'react-router-dom'
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { Coffee, Play } from 'lucide-react'
import { api } from '../api/client'
import type { components } from '../api/schema'
import { clsx, Spinner } from './ui'
import { useAuth } from '../lib/auth'

type TodayMe = components['schemas']['TodayMeDto']
type BreaksMe = components['schemas']['BreaksMeDto']

export const fmtClock = (s: number) => {
  const h = Math.floor(s / 3600), m = Math.floor((s % 3600) / 60), sec = s % 60
  return `${h}:${m.toString().padStart(2, '0')}:${sec.toString().padStart(2, '0')}`
}

/** Share of the 8h day with one decimal: 47 min = 9.8% (never rounded down to 0%). */
export const pctText = (secs: number, target: number) => {
  const p = target > 0 ? (secs / target) * 100 : 0
  return `${p >= 100 ? Math.round(p) : p.toFixed(1)}%`
}

/** Pause / resume: one break for the person, shared with the desktop app. */
export function useBreakActions() {
  const qc = useQueryClient()
  return useMutation({
    mutationFn: (a: 'pause' | 'resume') => api.post<BreaksMe>(`/api/breaks/${a}`, a === 'pause' ? {} : undefined),
    onSuccess: (d) => { qc.setQueryData(['breaks-me'], d); qc.invalidateQueries({ queryKey: ['today-me'] }); qc.invalidateQueries({ queryKey: ['today-team'] }) },
  })
}

/**
 * Today's time as recorded by the desktop app (the only clock), minus breaks, toward the 8h day.
 * Break / Resume works the same here and in the app. Admins are not tracked, so they don't see it.
 */
export function DayCounter() {
  const { isAdmin, me } = useAuth()
  const { data } = useQuery({ queryKey: ['today-me'], queryFn: () => api.get<TodayMe>('/api/today/me'), refetchInterval: 5_000, refetchIntervalInBackground: true, enabled: !isAdmin })
  const act = useBreakActions()
  const [, tick] = useState(0)
  // 200 ms: the second changes within a fifth of a second of the desktop app's, which uses the same rule.
  useEffect(() => { const t = setInterval(() => tick((x) => x + 1), 200); return () => clearInterval(t) }, [])
  // The running clock also shows in the browser tab title, so it is visible from the tab strip while you work in other tabs.
  // A background tab's own timers are slowed down by the browser (to once a minute after a few minutes), so the
  // second-by-second tick comes from a Web Worker, which is not slowed.
  const latest = useRef(data)
  latest.current = data
  useEffect(() => {
    if (isAdmin) return
    const BASE = 'DDD Productivity'
    const paint = () => {
      const t = latest.current
      if (!t) { document.title = BASE; return }
      const same = new Date().toDateString() === new Date(t.serverUtc).toDateString()
      const s = !same ? 0 : t.running && t.countingFromUtc ? Math.max(0, Math.floor((Date.now() - new Date(t.countingFromUtc).getTime()) / 1000)) : t.secondsToday
      document.title = t.onBreak ? `⏸ On break · ${BASE}` : t.running ? `▶ ${fmtClock(s)} · ${BASE}` : BASE
    }
    const url = URL.createObjectURL(new Blob(['setInterval(() => postMessage(0), 1000)'], { type: 'text/javascript' }))
    const w = new Worker(url)
    w.onmessage = paint
    paint()
    return () => { w.terminate(); URL.revokeObjectURL(url); document.title = BASE }
  }, [isAdmin])
  if (isAdmin || !data) return null
  const sameDay = new Date().toDateString() === new Date(data.serverUtc).toDateString()
  // Counting: exactly now - countingFrom (the server's fixed moment), the same rule the desktop app uses.
  const secs = !sameDay ? 0 : data.running && data.countingFromUtc
    ? Math.max(0, Math.floor((Date.now() - new Date(data.countingFromUtc).getTime()) / 1000))
    : data.secondsToday
  const pct = Math.min(100, (secs / data.targetSeconds) * 100)
  const onBreak = !!data.onBreak
  const breakFor = onBreak && data.breakSinceUtc ? Math.max(0, Math.floor((Date.now() - new Date(data.breakSinceUtc).getTime()) / 1000)) : 0
  return (
    <div className={clsx('overflow-hidden rounded-lg bg-brand-700 p-3 shadow-sm transition', data.running && !data.onBreak && 'ring-2 ring-emerald-400/70 shadow-[0_0_18px_rgba(52,211,153,0.35)]')}>
      <div className="rounded-xl bg-white/5 p-3 ring-1 ring-white/10">
        <div className="flex items-center justify-between">
          <span className="text-[11px] font-semibold uppercase tracking-wide text-white/50">Today</span>
          <span className={clsx('flex items-center gap-1.5 text-[11px] font-medium', onBreak ? 'text-amber-300' : data.running ? 'text-emerald-300' : 'text-white/50')}>
            <span className={clsx('h-1.5 w-1.5 rounded-full', onBreak ? 'bg-amber-400' : data.running ? 'animate-pulse bg-emerald-400' : 'bg-white/30')} />
            {onBreak ? `On break ${fmtClock(breakFor)}` : data.running ? 'Running' : 'Not running'}
          </span>
        </div>
        <div className="mt-1 flex items-end justify-between gap-2">
          <Link to={`/productivity/activity/${me?.id}/${new Date().toLocaleDateString('en-CA')}`} title="Open my records for today"
            className="rounded-md font-mono text-2xl font-semibold tabular-nums text-white underline-offset-4 hover:underline">{fmtClock(secs)}</Link>
          <button onClick={() => act.mutate(onBreak ? 'resume' : 'pause')} disabled={act.isPending}
            className={clsx('mb-0.5 inline-flex items-center gap-1 rounded-lg px-2.5 py-1.5 text-xs font-semibold text-white transition',
              onBreak ? 'bg-emerald-600 hover:bg-emerald-500' : 'bg-amber-600 hover:bg-amber-500')}>
            {act.isPending ? <Spinner className="h-3 w-3" /> : onBreak ? <Play className="h-3 w-3" /> : <Coffee className="h-3 w-3" />} {onBreak ? 'Resume' : 'Break'}
          </button>
        </div>
        <div className="mt-2 h-1.5 overflow-hidden rounded-full bg-white/10"><div className="h-full rounded-full bg-emerald-400 transition-all" style={{ width: `${pct}%` }} /></div>
        <p className="mt-1 text-[11px] text-white/50">{pctText(secs, data.targetSeconds)} of 8h day{data.breakSecondsToday ? ` · breaks ${fmtClock(data.breakSecondsToday)}` : ''}</p>
      </div>
    </div>
  )
}
