import { useEffect, useState } from 'react'
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { Coffee } from 'lucide-react'
import { api } from '../api/client'
import type { components } from '../api/schema'
import { clsx, Spinner } from './ui'
import { useAuth } from '../lib/auth'

type BreaksMe = components['schemas']['BreaksMeDto']

const hm = (iso: string) => new Date(iso).toLocaleTimeString([], { hour: '2-digit', minute: '2-digit', hour12: false })
const dur = (s: number) => { const h = Math.floor(s / 3600), m = Math.round((s % 3600) / 60); return h ? `${h}h ${m}m` : `${m} min` }

/**
 * "You were on a break for 45 min (12:30–13:15). Record it?" — after Pause/Resume (website or app) or a stop the
 * desktop app noticed. Record break = not counted; I was working = counted. No answer in 10 min = recorded as a break.
 * The same question shows in the desktop app; answering in either place closes it in both.
 */
export function BreakPrompt() {
  const { isAdmin } = useAuth()
  const qc = useQueryClient()
  const { data } = useQuery({ queryKey: ['breaks-me'], queryFn: () => api.get<BreaksMe>('/api/breaks/me'), refetchInterval: 5_000, refetchIntervalInBackground: true, enabled: !isAdmin })
  const [reason, setReason] = useState('Lunch')
  const [, tick] = useState(0)
  useEffect(() => { const t = setInterval(() => tick((x) => x + 1), 1000); return () => clearInterval(t) }, [])
  const q = data?.pending[0]
  useEffect(() => { if (q) setReason(q.reason ?? 'Lunch') }, [q?.id]) // eslint-disable-line react-hooks/exhaustive-deps
  const decide = useMutation({
    mutationFn: (isBreak: boolean) => api.post<BreaksMe>(`/api/breaks/${q!.id}/decide`, { isBreak, reason: isBreak ? reason : null }),
    onSuccess: (d) => { qc.setQueryData(['breaks-me'], d); qc.invalidateQueries({ queryKey: ['today-me'] }) },
  })
  if (isAdmin || !q || !q.endUtc) return null
  const left = q.autoAtUtc ? Math.max(0, Math.floor((new Date(q.autoAtUtc).getTime() - Date.now()) / 1000)) : 0
  if (q.autoAtUtc && left === 0) { qc.invalidateQueries({ queryKey: ['breaks-me'] }) }
  return (
    <div className="fixed inset-0 z-50 flex items-end justify-center bg-slate-900/40 p-4 sm:items-center">
      <div className="w-full max-w-sm rounded-xl bg-white p-5 shadow-xl dark:bg-slate-900">
        <div className="flex items-center gap-3">
          <span className="grid h-10 w-10 place-items-center rounded-full bg-amber-100 text-amber-700"><Coffee className="h-5 w-5" /></span>
          <div>
            <p className="text-base font-semibold text-slate-900 dark:text-white">Break {dur(q.seconds)}</p>
            <p className="text-sm text-slate-500">{hm(q.startUtc)} – {hm(q.endUtc)}</p>
          </div>
        </div>
        <div className="mt-4 flex flex-wrap gap-2">
          {data!.reasons.map((r) => (
            <button key={r} onClick={() => setReason(r)}
              className={clsx('rounded-full px-3 py-1 text-sm font-medium ring-1 transition',
                reason === r ? 'bg-brand-700 text-white ring-brand-700' : 'text-slate-600 ring-slate-300 hover:bg-slate-50 dark:text-slate-300')}>
              {r}
            </button>
          ))}
        </div>
        <div className="mt-5 flex gap-2">
          <button className="btn-primary flex-1" disabled={decide.isPending} onClick={() => decide.mutate(true)}>{decide.isPending && decide.variables === true && <Spinner />}Record break</button>
          <button className="btn-ghost flex-1 ring-1 ring-slate-300" disabled={decide.isPending} onClick={() => decide.mutate(false)}>{decide.isPending && decide.variables === false && <Spinner />}I was working</button>
        </div>
        {q.autoAtUtc && <p className="mt-3 text-center text-xs text-slate-400">Recorded as a break in {Math.floor(left / 60)}:{String(left % 60).padStart(2, '0')}</p>}
      </div>
    </div>
  )
}
