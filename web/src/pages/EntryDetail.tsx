import { useState } from 'react'
import { Link, useNavigate, useParams } from 'react-router-dom'
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { ArrowLeft, Ban, Briefcase, Calendar, Check, FileClock, FileX, Gauge, Keyboard, LogIn, LogOut, Moon, Pencil, Search, Timer, Trash2, UserCircle2 } from 'lucide-react'
import { api, ApiError, type Audit, type Entry } from '../api/client'
import type { components } from '../api/schema'
import { Confirm, ErrorState, IconButton, Loading, StatusBadge, clsx, useToast } from '../components/ui'
import { StatTile } from '../components/pmp'
import { useAuth } from '../lib/auth'
import { fmtDateTime, fmtMinutes, fmtNum } from '../lib/format'

type Day = components['schemas']['DayAnalysisDto']
const clockTime = (iso?: string | null) => (iso ? new Date(iso).toLocaleTimeString('en-GB', { hour: '2-digit', minute: '2-digit' }) : '—')

const hms = (mins: number) => `${String(Math.floor(mins / 60)).padStart(2, '0')}:${String(mins % 60).padStart(2, '0')}:00`
const dmy = (d: string) => `${d.slice(8, 10)}/${d.slice(5, 7)}/${d.slice(0, 4)}`
const secs = (s: number) => fmtMinutes(Math.round(s / 60))
const weekBefore = (d: string) => { const dt = new Date(`${d}T00:00:00`); dt.setDate(dt.getDate() - 6); return dt.toISOString().slice(0, 10) }
const initialsOf = (name: string) => name.split(/\s+/).filter(Boolean).slice(0, 2).map((w) => w[0]).join('').toUpperCase()
const pretty = (name: string) => name.replace(/_/g, ' ')

const AUDIT_LABEL: Record<string, string> = {
  create: 'Created', update: 'Edited', delete: 'Deleted', approve: 'Approved', reject: 'Rejected', task_start: 'Started',
}
const AUDIT_TONE: Record<string, string> = {
  create: 'bg-brand-500', update: 'bg-slate-400', delete: 'bg-accent', approve: 'bg-emerald-500', reject: 'bg-amber-500', task_start: 'bg-slate-400',
}

/** One productivity entry, read in full on its own page — not a modal, so it can be linked to, shared and read without losing the grid underneath. */
export default function EntryDetailPage() {
  const { id } = useParams()
  const nav = useNavigate()
  const toast = useToast()
  const qc = useQueryClient()
  const { me, can, isSupervisor } = useAuth()
  const [del, setDel] = useState(false)
  const [reject, setReject] = useState(false)
  const [note, setNote] = useState('')

  const { data: e, isLoading, error } = useQuery({ queryKey: ['entry', id], queryFn: () => api.get<Entry>(`/api/entries/${id}`) })
  const { data: audit } = useQuery({ queryKey: ['entry-audit', id], queryFn: () => api.get<Audit[]>(`/api/entries/${id}/audit`), enabled: !!e })
  // Basic "what happened that day" - same source the desktop app reads, so the numbers always agree.
  const { data: day } = useQuery({
    queryKey: ['activity', e?.employeeId, e?.workDate],
    queryFn: () => api.get<Day>(`/api/activity/${e!.employeeId}/${e!.workDate}`),
    enabled: !!e && e.status !== 'InProgress' && !e.projectIsInternal,
  })

  const invalidate = () => ['entry', 'entries', 'entry-audit', 'pending-count', 'dashboard'].forEach((k) => qc.invalidateQueries({ queryKey: [k] }))
  const review = useMutation({
    mutationFn: (b: { action: 'Approve' | 'Reject'; note?: string }) => api.post('/api/entries/review', { ids: [Number(id)], ...b }),
    onSuccess: (_, v) => { toast.success(v.action === 'Approve' ? 'Entry approved' : 'Entry rejected'); setReject(false); setNote(''); invalidate() },
    onError: toast.error,
  })
  const remove = useMutation({
    mutationFn: () => api.del(`/api/entries/${id}`),
    onSuccess: () => { toast.success('Entry deleted'); nav(-1 as unknown as string) },
    onError: toast.error,
  })

  if (isLoading) return <section className="card p-6"><Loading rows={8} /></section>
  if (error instanceof ApiError && error.status === 404) return (
    <section className="card flex flex-col items-center gap-3 px-6 py-16 text-center">
      <span className="flex h-14 w-14 items-center justify-center rounded-full bg-slate-100 text-slate-400 dark:bg-slate-800"><FileX className="h-7 w-7" /></span>
      <div>
        <h1 className="text-base font-semibold text-slate-900 dark:text-white">This productivity entry doesn't exist</h1>
        <p className="mt-1 text-sm text-slate-500">Entry #{id} isn't there anymore — it may have been deleted, or the link is out of date.</p>
      </div>
      <button onClick={() => nav('/productivity-entries')} className="btn-secondary mt-1"><ArrowLeft className="h-4 w-4" /> Back to Productivity Entries</button>
    </section>
  )
  if (error || !e) return <section className="card p-6"><ErrorState error={error} /></section>

  const reviewable = can('ApproveProductivity') && e.employeeId !== me?.id && e.status === 'Pending'
  const canEdit = e.status !== 'InProgress' && me?.role === 'Admin'
  const totalTracked = (e.idleSeconds ?? 0) + (e.activeSeconds ?? 0)
  const idlePct = e.hasDeviceData && totalTracked > 0 ? Math.round(((e.idleSeconds ?? 0) / totalTracked) * 100) : null

  const Row = ({ k, v }: { k: string; v: React.ReactNode }) => (
    <div className="flex items-start justify-between gap-3 py-2 text-sm">
      <span className="text-slate-500">{k}</span>
      <span className="text-right font-medium text-slate-900 dark:text-slate-100">{v}</span>
    </div>
  )

  return (
    <div className="space-y-4">
      <button onClick={() => nav(-1)} className="inline-flex items-center gap-1.5 text-sm font-medium text-slate-500 hover:text-slate-800 dark:hover:text-slate-200">
        <ArrowLeft className="h-4 w-4" /> Back
      </button>

      <div className="grid gap-4 lg:grid-cols-3 lg:items-start">
        {/* ---------- Main ---------- */}
        <section className="card overflow-hidden lg:col-span-2">
          <div className="flex flex-col gap-4 border-b border-slate-100 px-6 py-5 sm:flex-row sm:items-center sm:justify-between dark:border-slate-800">
            <div className="flex items-center gap-4">
              <span className="flex h-14 w-14 shrink-0 items-center justify-center rounded-full bg-brand-50 text-xl font-semibold text-brand-700 ring-1 ring-inset ring-brand-100 dark:bg-brand-500/10 dark:text-sky-400 dark:ring-sky-900">{initialsOf(e.employeeName)}</span>
              <div className="min-w-0">
                <p className="text-xs font-semibold uppercase tracking-wide text-slate-400">Productivity entry · {e.employeeCode}</p>
                <h1 className="mt-0.5 truncate text-lg font-semibold text-slate-900 dark:text-white">{e.employeeName}</h1>
                <p className="mt-0.5 truncate text-sm text-slate-500">{pretty(e.projectName)} · {pretty(e.taskName)} · {pretty(e.subtaskName)}</p>
              </div>
            </div>
            <StatusBadge status={e.status} />
          </div>

          <div className="flex flex-wrap items-center justify-between gap-3 border-b border-slate-100 bg-slate-50/70 px-5 py-3 dark:border-slate-800 dark:bg-slate-800/40">
            <p className="flex items-center gap-1.5 text-sm text-slate-500"><Calendar className="h-4 w-4" /> {dmy(e.workDate)} · {e.startTime.slice(0, 5)} – {e.endTime.slice(0, 5)}</p>
            <div className="flex items-center gap-2">
              {reviewable && <>
                <IconButton icon={Check} tone="green" label="Approve" onClick={() => review.mutate({ action: 'Approve' })} />
                <IconButton icon={Ban} tone="amber" label="Reject" onClick={() => setReject(true)} />
              </>}
              {canEdit && <>
                <IconButton icon={Pencil} tone="brand" label="Edit" onClick={() => nav(`/productivity-entries/${id}/update`)} />
                <IconButton icon={Trash2} tone="red" label="Delete" onClick={() => setDel(true)} />
              </>}
            </div>
          </div>

          {/* ---------- Basic "what happened that day" - not applicable to leave/break/downtime entries ---------- */}
          {!e.projectIsInternal && (
            <div className="border-b border-slate-100 px-5 py-4 dark:border-slate-800">
              <div className="flex flex-wrap items-center justify-between gap-2">
                <h2 className="flex items-center gap-1.5 text-xs font-semibold uppercase tracking-wide text-slate-400">That day, on their computer</h2>
                {me?.role === 'Admin' && (
                  <Link to={`/productivity/activity/${e.employeeId}/${e.workDate}`} className="inline-flex items-center gap-1 text-xs font-medium text-brand-600 hover:underline dark:text-sky-400">
                    <Search className="h-3.5 w-3.5" /> Detailed logs (apps, sites, full timeline)
                  </Link>
                )}
              </div>
              {!day ? (
                <p className="mt-2 text-sm text-slate-400">No computer activity recorded for this day.</p>
              ) : (
                <div className="mt-2 grid grid-cols-3 gap-3 text-center text-sm">
                  <div><p className="flex items-center justify-center gap-1 font-semibold text-slate-800 dark:text-slate-100"><LogIn className="h-3.5 w-3.5 text-emerald-600" />{clockTime(day.firstOnUtc)}</p><p className="text-xs text-slate-500">Started computer</p></div>
                  <div><p className="font-semibold text-slate-800 dark:text-slate-100">{secs(day.workedSeconds ?? day.activeSeconds)}</p><p className="text-xs text-slate-500">Worked that day</p></div>
                  <div><p className="flex items-center justify-center gap-1 font-semibold text-slate-800 dark:text-slate-100"><LogOut className="h-3.5 w-3.5 text-accent" />{clockTime(day.lastOffUtc)}</p><p className="text-xs text-slate-500">Turned off</p></div>
                </div>
              )}
              {isSupervisor && (
                <Link to={`/productivity/attendance?from=${weekBefore(e.workDate)}&to=${e.workDate}&q=${e.employeeCode}`} className="mt-3 inline-flex items-center gap-1 text-xs font-medium text-brand-600 hover:underline dark:text-sky-400">
                  Export this week's log as PDF
                </Link>
              )}
            </div>
          )}

          {/* ---------- Key numbers ---------- */}
          <div className={clsx('grid grid-cols-2 gap-3 p-5', !e.projectIsInternal && 'sm:grid-cols-4')}>
            <StatTile label="Duration" value={hms(e.durationMinutes).slice(0, 5)} icon={<Timer />} tone="navy" />
            <StatTile label="Units completed" value={fmtNum(e.unitsCompleted)} sub={e.unitType} icon={<Briefcase />} tone="steel" />
            {!e.projectIsInternal && <>
              <StatTile label="% of target" value={e.percentOfTarget != null ? `${Math.round(e.percentOfTarget)}%` : '—'} icon={<Gauge />} tone={e.percentOfTarget != null && e.percentOfTarget < 90 ? 'red' : 'green'} />
              <StatTile label="Idle time" value={idlePct != null ? `${idlePct}%` : '—'} sub={e.hasDeviceData ? secs(e.idleSeconds ?? 0) : 'No device data'} icon={<Moon />} tone={idlePct != null && idlePct >= 40 ? 'amber' : 'steel'} />
            </>}
          </div>

          {/* ---------- Details ---------- */}
          <div className={clsx('grid gap-x-8 border-t border-slate-100 px-5 py-4 dark:border-slate-800', !e.projectIsInternal && 'sm:grid-cols-2')}>
            <div>
              <h2 className="mb-1 flex items-center gap-1.5 text-xs font-semibold uppercase tracking-wide text-slate-400"><UserCircle2 className="h-3.5 w-3.5" /> Who &amp; when</h2>
              <div className="divide-y divide-slate-100 dark:divide-slate-800">
                <Row k="Employee" v={`${e.employeeName} (${e.employeeCode})`} />
                <Row k="Break / Typing practice" v={`${e.breakMinutes} min / ${e.typingPracticeMinutes} min`} />
                <Row k="Entered by" v={e.createdBy ?? '—'} />
              </div>
            </div>
            {(!e.projectIsInternal || e.lowReason || e.reviewNote) && (
              <div>
                <h2 className="mb-1 flex items-center gap-1.5 text-xs font-semibold uppercase tracking-wide text-slate-400"><Briefcase className="h-3.5 w-3.5" /> Output</h2>
                <div className="divide-y divide-slate-100 dark:divide-slate-800">
                  {!e.projectIsInternal && <>
                    <Row k="Target / hour" v={e.targetPerHour ?? '—'} />
                    <Row k="Units / hour" v={fmtNum(e.unitsPerHour, 1)} />
                  </>}
                  {e.lowReason && <Row k="Reason for low productivity" v={<span className="max-w-[220px] text-right">{e.lowReason}</span>} />}
                  {e.reviewNote && <Row k="Reviewer note" v={<span className="max-w-[220px] text-right">{e.reviewNote}</span>} />}
                </div>
              </div>
            )}
          </div>

          {/* ---------- Idle time breakdown, from the laptop agent for this exact window ---------- */}
          {!e.projectIsInternal && e.hasDeviceData && (
            <div className="border-t border-slate-100 px-5 py-4 dark:border-slate-800">
              <h2 className="mb-2 flex items-center gap-1.5 text-xs font-semibold uppercase tracking-wide text-slate-400"><Moon className="h-3.5 w-3.5" /> Idle time during this entry</h2>
              <div className="flex h-2.5 overflow-hidden rounded-full bg-slate-100 dark:bg-slate-800">
                <div className="bg-emerald-500" style={{ width: `${100 - (idlePct ?? 0)}%` }} />
                <div className="bg-amber-400" style={{ width: `${idlePct ?? 0}%` }} />
              </div>
              <div className="mt-3 grid grid-cols-3 gap-3 text-center text-sm">
                <div><p className="font-semibold text-emerald-600">{secs(e.activeSeconds ?? 0)}</p><p className="text-xs text-slate-500">Active</p></div>
                <div><p className="font-semibold text-amber-600">{secs(e.idleSeconds ?? 0)}</p><p className="text-xs text-slate-500">Idle</p></div>
                <div className="flex flex-col items-center"><p className="flex items-center gap-1 font-semibold text-slate-700 dark:text-slate-200"><Keyboard className="h-3.5 w-3.5" />{secs(e.inputSeconds ?? 0)}</p><p className="text-xs text-slate-500">Keyboard / mouse</p></div>
              </div>
              {idlePct != null && idlePct >= 40 && (
                <p className="mt-3 rounded-md bg-amber-50 px-3 py-2 text-xs font-medium text-amber-800 dark:bg-amber-500/10 dark:text-amber-300">
                  {idlePct}% idle during this entry's time — worth a quick look if this is unusual for {e.employeeName.split(' ')[0]}.
                </p>
              )}
            </div>
          )}
        </section>

        {/* ---------- Side: this entry's own history ---------- */}
        <section className="card p-5 lg:sticky lg:top-4">
          <h2 className="mb-3 flex items-center gap-1.5 text-xs font-semibold uppercase tracking-wide text-slate-400"><FileClock className="h-3.5 w-3.5" /> History</h2>
          {!audit ? (
            <Loading rows={3} />
          ) : audit.length === 0 ? (
            <p className="text-sm text-slate-400">Nothing logged yet.</p>
          ) : (
            <ol className="space-y-4">
              {audit.map((a) => (
                <li key={a.id} className="relative pl-5">
                  <span className={clsx('absolute left-0 top-1 h-2.5 w-2.5 rounded-full', AUDIT_TONE[a.action] ?? 'bg-slate-400')} />
                  <p className="text-sm font-medium text-slate-900 dark:text-slate-100">{AUDIT_LABEL[a.action] ?? a.action}</p>
                  <p className="text-xs text-slate-500">{a.actor ?? 'system'} · {fmtDateTime(a.at)}</p>
                </li>
              ))}
            </ol>
          )}
        </section>
      </div>

      <Confirm open={del} title="Delete this entry?" danger confirmLabel="Delete entry" busy={remove.isPending}
        message={<>This removes {e.employeeName}'s entry for <b>{e.taskName}</b> on {dmy(e.workDate)}. The deletion is recorded in the audit log.</>}
        onConfirm={() => remove.mutate()} onClose={() => setDel(false)} />
      <Confirm open={reject} title="Reject this entry?" confirmLabel="Reject" danger busy={review.isPending}
        message="The employee will see your reason and can correct and resubmit."
        onConfirm={() => review.mutate({ action: 'Reject', note })} onClose={() => setReject(false)}>
        <textarea className="input mt-3" rows={3} placeholder="Reason (required)" value={note} onChange={(ev) => setNote(ev.target.value)} />
      </Confirm>
    </div>
  )
}
