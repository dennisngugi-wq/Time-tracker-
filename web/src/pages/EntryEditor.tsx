import { useEffect, useMemo, useRef, useState } from 'react'
import { Link, useNavigate, useParams, useSearchParams } from 'react-router-dom'
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { AlertTriangle, ArrowLeft, Laptop, Save, Undo2 } from 'lucide-react'
import { api, ApiError, type Entry, type EntrySaveResult, type EntryUpsert } from '../api/client'
import { Combobox } from '../components/Combobox'
import { DatePicker, TimePicker } from '../components/DatePicker'
import { useLookups } from '../components/pickers'
import { Loading, clsx, useToast, Spinner } from '../components/ui'
import { pctText } from '../components/DayCounter'
import { useAuth } from '../lib/auth'
import { durationMinutes, fmtMinutes, today } from '../lib/format'
import type { components } from '../api/schema'

type Suggestion = components['schemas']['EntrySuggestion']
/** '01:30' -> 90 ; '' -> 0 */
const toMin = (v: string) => { if (!v) return 0; const [h, m = '0'] = v.split(':'); return (+h || 0) * 60 + (+m || 0) }
/**
 * People write 12-hour times: start 8:00 and end 5:00 means 08:00 to 17:00, not a night shift.
 * If the end is not after the start, but adding 12 hours makes it a normal day, use the afternoon time.
 */
const smartEnd = (start: string, end: string) => {
  if (!start || !end || end > start) return end
  const [eh, em] = end.split(':').map(Number)
  const pm = `${String(eh + 12).padStart(2, '0')}:${String(em).padStart(2, '0')}`
  return eh < 12 && pm > start ? pm : end
}
const hm = (mins: number) => (mins ? `${String(Math.floor(mins / 60)).padStart(2, '0')}:${String(mins % 60).padStart(2, '0')}` : '')

const LOW = 90

type Form = {
  projectId: number | ''; taskId: number | ''; subtaskId: number | ''; employeeId: number | ''
  startTime: string; endTime: string; workDate: string; breakMinutes: string; typingPracticeMinutes: string
  unitsCompleted: string; lowReason: string
  /** Typed by the person only when the system has no target for the subtask (optional). */
  targetPerHour: string
}
const blank = (): Form => ({
  projectId: '', taskId: '', subtaskId: '', employeeId: '', startTime: '', endTime: '', workDate: today(),
  breakMinutes: '', typingPracticeMinutes: '', unitsCompleted: '0', lowReason: '', targetPerHour: '',
})

/** "Create Productivity Entry": the PMP form, same fields in the same order, with searchable dropdowns and checks. */
export default function EntryEditor() {
  const { id } = useParams()
  const editing = !!id
  const nav = useNavigate()
  const qc = useQueryClient()
  const toast = useToast()
  const { me, can } = useAuth()
  const isSupervisor = can('CreateForOthers')
  const { data: lookups, isLoading } = useLookups()
  // "Fill PRS" from the activity page: ?date=&start=&end=&employeeId=
  const [sp] = useSearchParams()
  // A new entry survives a page reload: the form is kept in this browser until it is saved (or 12 hours pass).
  const DRAFT = 'prs-entry-draft'
  const [f, setF] = useState<Form>(() => {
    if (!editing && !sp.get('date') && !sp.get('start')) {
      try {
        const d = JSON.parse(localStorage.getItem(DRAFT) ?? 'null')
        if (d && Date.now() - d.at < 12 * 3600_000) return { ...blank(), ...d.form }
      } catch { /* ignore a broken draft */ }
    }
    return {
      ...blank(), workDate: sp.get('date') ?? today(), startTime: sp.get('start') ?? '', endTime: sp.get('end') ?? '',
      employeeId: sp.get('employeeId') ? Number(sp.get('employeeId')) : '',
    }
  })
  useEffect(() => {
    if (editing) return
    try { localStorage.setItem(DRAFT, JSON.stringify({ at: Date.now(), form: f })) } catch { /* private mode */ }
  }, [f, editing])
  const [errors, setErrors] = useState<string[]>([])
  const errorRef = useRef<HTMLDivElement>(null)
  useEffect(() => { if (errors.length) errorRef.current?.scrollIntoView({ behavior: 'smooth', block: 'start' }) }, [errors])

  const existing = useQuery({ queryKey: ['entry', id], queryFn: () => api.get<Entry>(`/api/entries/${id}`), enabled: editing })
  useEffect(() => {
    const e = existing.data
    if (e) setF({
      projectId: e.projectId, taskId: e.taskId, subtaskId: e.subtaskId, employeeId: e.employeeId,
      startTime: e.startTime.slice(0, 5), endTime: e.endTime.slice(0, 5), workDate: e.workDate,
      breakMinutes: hm(e.breakMinutes), typingPracticeMinutes: hm(e.typingPracticeMinutes),
      unitsCompleted: String(e.unitsCompleted), lowReason: e.lowReason ?? '', targetPerHour: e.targetPerHour != null ? String(e.targetPerHour) : '',
    })
  }, [existing.data])
  useEffect(() => { if (!isSupervisor && me && !editing) setF((x) => ({ ...x, employeeId: me.id })) }, [isSupervisor, me, editing])

  // ---- Laptop autofill: if the agent recorded activity, pre-fill times for the employee to confirm ----
  const [auto, setAuto] = useState<Suggestion | null>(null)
  const suggestion = useQuery({
    queryKey: ['suggestion', f.employeeId, f.workDate],
    queryFn: () => api.get<Suggestion | undefined>('/api/entries/suggestion', { employeeId: f.employeeId, date: f.workDate }),
    enabled: !editing && !!f.employeeId && !!f.workDate,
  })
  useEffect(() => {
    const sg = suggestion.data
    if (!sg || editing) { setAuto(null); return }
    setF((x) => (x.startTime || x.endTime ? x : { ...x, startTime: sg.start.slice(0, 5), endTime: sg.end.slice(0, 5), breakMinutes: hm(sg.suggestedBreakMinutes) }))
    setAuto(sg)
  }, [suggestion.data, editing])

  // ---- Project / Task / Subtask: start from their last entry (or assignment); they can change them ----
  type Defaults = { projectId: number | null; taskId: number | null; subtaskId: number | null; source: string | null }
  const defaults = useQuery({
    queryKey: ['entry-defaults', f.employeeId],
    queryFn: () => api.get<Defaults>('/api/entries/defaults', { employeeId: f.employeeId }),
    enabled: !editing && !!f.employeeId,
  })
  const [prefilled, setPrefilled] = useState<string | null>(null)
  const filledFor = useRef<number | ''>('')
  useEffect(() => {
    const d = defaults.data
    if (!d || editing || !lookups || filledFor.current === f.employeeId) return
    filledFor.current = f.employeeId // once per person; clearing the project afterwards keeps it empty
    if (f.projectId || !d.projectId) return // they already picked something: never overwrite
    const p = lookups.projects.find((x) => x.id === d.projectId)
    if (!p) return // not a project they may log on (any more)
    const t = p.tasks.find((x) => x.id === d.taskId)
    const sub = t?.subtasks.find((x) => x.id === d.subtaskId) ?? (t?.subtasks.length === 1 ? t.subtasks[0] : undefined)
    setF((x) => ({ ...x, projectId: p.id, taskId: t?.id ?? '', subtaskId: sub?.id ?? '' }))
    setPrefilled(d.source)
  }, [defaults.data, lookups, editing, f.employeeId, f.projectId])

  const project = lookups?.projects.find((p) => p.id === f.projectId)
  const task = project?.tasks.find((t) => t.id === f.taskId)
  const subtask = task?.subtasks.find((s) => s.id === f.subtaskId)
  // Target comes from the chosen subtask (PMP sets targets per subtask); empty until a subtask is picked.
  // The system's target (subtask, else task) wins; without one the person may type it in (optional).
  const dbTarget = subtask ? (subtask.targetPerHour ?? task?.targetPerHour ?? null) : null
  const ownTarget = Number(f.targetPerHour) > 0 ? Number(f.targetPerHour) : null
  const target = dbTarget ?? (subtask ? ownTarget : null)
  const set = <K extends keyof Form>(k: K, v: Form[K]) => setF((x) => ({ ...x, [k]: v }))

  const calc = useMemo(() => {
    const duration = durationMinutes(f.startTime, f.endTime)
    const work = duration - toMin(f.breakMinutes) - toMin(f.typingPracticeMinutes)
    const units = Number(f.unitsCompleted) || 0
    const pct = target && work > 0 ? (units / ((target * work) / 60)) * 100 : null
    return { duration, work, pct }
  }, [f, target])
  const needsReason = calc.pct != null && calc.pct < LOW

  const save = useMutation({
    mutationFn: (body: EntryUpsert) => editing ? api.put<EntrySaveResult>(`/api/entries/${id}`, body) : api.post<EntrySaveResult>('/api/entries', body),
    onSuccess: (res) => {
      try { localStorage.removeItem(DRAFT) } catch { /* ignore */ }
      ['entries', 'dashboard', 'pending-count', 'today-team'].forEach((k) => qc.invalidateQueries({ queryKey: [k] }))
      const pending = res.saved.some((s) => s.status === 'Pending')
      toast.success(editing ? 'Productivity entry updated' : `Productivity entry saved${pending ? ', waiting for supervisor approval' : ''}`, res.warnings)
      setErrors([])
      if (editing) nav('/productivity-entries')
      else setF((x) => ({ ...blank(), projectId: x.projectId, taskId: x.taskId, subtaskId: x.subtaskId, workDate: x.workDate, employeeId: isSupervisor ? '' : x.employeeId }))
    },
    onError: (e) => { if (e instanceof ApiError && e.errors.length) setErrors(e.errors); else toast.error(e) },
  })

  const submit = (ev: React.FormEvent) => {
    ev.preventDefault()
    const missing: string[] = []
    if (!f.projectId) missing.push('Project Name cannot be blank.')
    if (!f.taskId) missing.push('Task Name cannot be blank.')
    if (!f.subtaskId) missing.push('Subtask Name cannot be blank.')
    if (!f.employeeId) missing.push('Employee cannot be blank.')
    if (!f.startTime) missing.push('Start Time cannot be blank.')
    if (!f.endTime) missing.push('End Time cannot be blank.')
    if (needsReason && !f.lowReason.trim()) missing.push(`Productivity is ${Math.round(calc.pct!)}% of target: Reason For Low Productivity cannot be blank.`)
    if (missing.length) { setErrors(missing); return }
    save.mutate({
      employeeIds: [Number(f.employeeId)], projectId: Number(f.projectId), taskId: Number(f.taskId), subtaskId: Number(f.subtaskId),
      workDate: f.workDate, startTime: `${f.startTime}:00`, endTime: `${f.endTime}:00`,
      breakMinutes: toMin(f.breakMinutes), typingPracticeMinutes: toMin(f.typingPracticeMinutes),
      unitsCompleted: Number(f.unitsCompleted) || 0, lowReason: f.lowReason.trim() || null,
      targetPerHour: dbTarget == null ? ownTarget : null,
    })
  }

  if (isLoading || (editing && existing.isLoading)) return <div className="card"><Loading rows={8} /></div>

  const expected = target && calc.work > 0 ? (target * calc.work) / 60 : null
  const pctTone = calc.pct == null ? 'text-slate-400' : calc.pct >= 100 ? 'text-emerald-600' : calc.pct >= LOW ? 'text-amber-600' : 'text-accent'
  const barTone = calc.pct == null ? 'bg-slate-300' : calc.pct >= 100 ? 'bg-emerald-500' : calc.pct >= LOW ? 'bg-amber-500' : 'bg-accent'

  return (
    <form onSubmit={submit} className="space-y-4">
      <div className="flex flex-wrap items-center gap-3">
        <Link to="/productivity-entries" className="btn-ghost -ml-2 px-2 text-sm"><ArrowLeft className="h-4 w-4" /> Back</Link>
        <div className="min-w-0 flex-1">
          <h1 className="text-xl font-semibold tracking-tight text-slate-900 dark:text-white">{editing ? 'Update Productivity Entry' : 'Create Productivity Entry'}</h1>
          <p className="text-[13px] text-slate-500">Fields with <span className="text-accent">*</span> are required. Unit type and target fill in from the subtask.</p>
        </div>
      </div>

      {errors.length > 0 && (
        <div ref={errorRef} className="alert-error scroll-mt-20" role="alert">
          <div className="flex items-start justify-between gap-3">
            <p className="mb-1 flex items-center gap-1.5 text-[15px] font-bold text-red-700 dark:text-red-300"><AlertTriangle className="h-5 w-5" /> Please fix the following input errors:</p>
            <button type="button" className="text-xs font-medium underline" onClick={() => setErrors([])}>Dismiss</button>
          </div>
          <ul className="list-disc pl-6">{errors.map((e, i) => <li key={i}>{e}</li>)}</ul>
        </div>
      )}

      <div className="grid items-start gap-4 lg:grid-cols-[minmax(0,1fr)_320px]">
        <div className="space-y-4">
          <Section n={1} title="Work" sub="Who did it and on which project, task and subtask">
            <div className="grid gap-4 sm:grid-cols-2">
              <F label="Employee" required>
                <Combobox placeholder="Select an Employee" disabled={!isSupervisor} value={f.employeeId}
                  options={(lookups?.employees ?? []).map((e) => ({ value: e.id, label: `${e.code} - ${e.fullName}` }))}
                  onChange={(v) => set('employeeId', v === '' ? '' : Number(v))} />
              </F>
              <F label="Project Name" required hint={prefilled && f.projectId ? (prefilled === 'current' ? 'current task' : prefilled === 'last' ? 'same as last entry' : 'assigned project') : undefined}>
                <Combobox placeholder="-- Project --" value={f.projectId}
                  options={(lookups?.projects ?? []).map((p) => ({ value: p.id, label: p.name }))}
                  onChange={(v) => setF((x) => ({ ...x, projectId: v === '' ? '' : Number(v), taskId: '', subtaskId: '' }))} />
              </F>
              <F label="Task Name" required>
                <Combobox placeholder={project ? '--- Task ---' : 'Select a project first'} disabled={!project} value={f.taskId}
                  options={(project?.tasks ?? []).map((t) => ({ value: t.id, label: t.name, hint: t.unitType }))}
                  onChange={(v) => {
                    const t = project?.tasks.find((x) => x.id === v)
                    setF((x) => ({ ...x, taskId: v === '' ? '' : Number(v), subtaskId: t?.subtasks.length === 1 ? t.subtasks[0].id : '' }))
                  }} />
              </F>
              <F label="Subtask Name" required>
                <Combobox placeholder={task ? '--- Subtask ---' : 'Select a task first'} disabled={!task} value={f.subtaskId}
                  options={(task?.subtasks ?? []).map((s) => ({ value: s.id, label: s.name, hint: s.targetPerHour ? `target ${s.targetPerHour}/h` : undefined }))}
                  onChange={(v) => set('subtaskId', v === '' ? '' : Number(v))} />
              </F>
            </div>
          </Section>

          <Section n={2} title="Time" sub="When the work happened">
            {auto && f.startTime === auto.start.slice(0, 5) && (
          <div className="flex flex-wrap items-start gap-3 rounded-lg border border-brand-600/30 bg-brand-50 p-3 text-[13px] text-slate-700 dark:bg-slate-800 dark:text-slate-200" role="status">
            <Laptop className="mt-0.5 h-5 w-5 shrink-0 text-brand-600" />
            <div className="min-w-0 flex-1">
              <p className="font-semibold text-slate-900 dark:text-white">Filled in from {isSupervisor && f.employeeId !== me?.id ? 'their' : 'your'} laptop activity. Please confirm or adjust.</p>
              {/* How the numbers add up, so this entry never looks "wrong" next to the day counter. */}
              <div className="mt-2 grid grid-cols-3 gap-2 text-center">
                <div className="rounded-md bg-white px-2 py-1.5 dark:bg-slate-900"><p className="text-[11px] text-slate-500">Today</p><p className="font-mono font-semibold">{fmtMinutes(auto.todayWorkedMinutes)}</p></div>
                <div className="rounded-md bg-white px-2 py-1.5 dark:bg-slate-900"><p className="text-[11px] text-slate-500">Already in PRS</p><p className="font-mono font-semibold">{fmtMinutes(auto.alreadyInPrsMinutes)}</p></div>
                <div className="rounded-md bg-white px-2 py-1.5 ring-1 ring-brand-600/40 dark:bg-slate-900"><p className="text-[11px] text-slate-500">This entry</p><p className="font-mono font-semibold text-brand-700 dark:text-brand-300">{fmtMinutes(auto.activeMinutes)}</p></div>
              </div>
              <p className="mt-1.5 text-xs text-slate-600 dark:text-slate-300">
                <b>{auto.start.slice(0, 5)}</b>{auto.startsAfterExistingEntry && ' (after what is already in your PRS)'} – <b>{auto.stillWorking ? 'now' : auto.end.slice(0, 5)}</b>
                {auto.idleMinutes > 0 && <> · idle {fmtMinutes(auto.idleMinutes)}</>}{auto.awayMinutes > 0 && <> · away {fmtMinutes(auto.awayMinutes)}</>}
                {auto.stillWorking && <> · still working: it stays <b>In progress</b> until you end the day</>}
              </p>
            </div>
            <button type="button" className="btn-ghost py-1 text-xs" onClick={() => { setF((x) => ({ ...x, startTime: '', endTime: '', breakMinutes: '' })); setAuto(null) }}><Undo2 className="h-3.5 w-3.5" /> Clear</button>
          </div>
        )}
            <div className="grid gap-4 sm:grid-cols-3">
              <F label="Date"><DatePicker max={today()} value={f.workDate} onChange={(v) => set('workDate', v)} /></F>
              <F label="Start Time" required><TimePicker value={f.startTime} onChange={(v) => setF((x) => ({ ...x, startTime: v, endTime: smartEnd(v, x.endTime) }))} /></F>
              <F label="End Time" required hint={f.startTime && f.endTime && f.endTime <= f.startTime ? 'next day: night shift' : undefined}>
                <TimePicker value={f.endTime} onChange={(v) => setF((x) => ({ ...x, endTime: smartEnd(x.startTime, v) }))} />
              </F>
              <F label="Break Time" hint="HH:MM"><TimePicker duration placeholder="00:00" value={f.breakMinutes} onChange={(v) => set('breakMinutes', v)} /></F>
              <F label="Typing Practice" hint="HH:MM"><TimePicker duration placeholder="00:00" value={f.typingPracticeMinutes} onChange={(v) => set('typingPracticeMinutes', v)} /></F>
            </div>
          </Section>

          <Section n={3} title="Output" sub="What was produced">
            <div className="grid gap-4 sm:grid-cols-3">
              <F label="Units Completed"><input type="number" min={0} step="any" inputMode="decimal" className="input" value={f.unitsCompleted} onChange={(e) => set('unitsCompleted', e.target.value)} /></F>
              <F label="Unit Type"><input className="input bg-slate-50 dark:bg-slate-800" value={task?.unitType ?? ''} placeholder="from the task" readOnly tabIndex={-1} /></F>
              {dbTarget != null || !subtask
                ? <F label="Target Productivity" hint="per hour"><input className="input bg-slate-50 dark:bg-slate-800" value={dbTarget ?? ''} placeholder="from the subtask" readOnly tabIndex={-1} title="Set on the project's subtask" /></F>
                : <F label="Target Productivity" hint="per hour, optional"><input type="number" min={0} step="any" inputMode="decimal" className="input" placeholder="No target set: type one if you know it" value={f.targetPerHour} onChange={(e) => set('targetPerHour', e.target.value)} /></F>}
              <div className="sm:col-span-3">
                <F label="Reason For Low Productivity" required={needsReason} hint={needsReason ? `below ${LOW}% of target` : undefined}>
                  <input className={clsx('input', needsReason && !f.lowReason.trim() && 'border-amber-400 ring-4 ring-amber-400/15')} value={f.lowReason} onChange={(e) => set('lowReason', e.target.value)} />
                </F>
              </div>
            </div>
          </Section>

        </div>

        {/* ---------- Live summary: what this entry adds up to ---------- */}
        <aside className="card sticky top-20 overflow-hidden">
          <div className="border-b border-slate-200 bg-gradient-to-r from-brand-50 to-white px-4 py-3 dark:border-slate-800 dark:from-slate-800/60 dark:to-slate-900">
            <h2 className="border-l-[3px] border-accent pl-3 text-sm font-semibold text-brand-700 dark:text-white">Summary</h2>
          </div>
          <dl className="divide-y divide-slate-100 text-sm dark:divide-slate-800">
            <Sum k="Worked" v={f.startTime && f.endTime && calc.work >= 0 ? fmtMinutes(calc.work) : '—'} sub={calc.work > 0 ? `${pctText(calc.work * 60, 8 * 3600)} of the 8h day` : undefined} />
            <Sum k="Unit type" v={task?.unitType ?? '—'} />
            <Sum k="Target per hour" v={target ?? '—'} sub={dbTarget == null && ownTarget != null ? 'typed in' : undefined} />
            <Sum k="Expected units" v={expected == null ? '—' : expected.toFixed(1)} />
            <Sum k="Units completed" v={f.unitsCompleted || '—'} />
          </dl>
          <div className="border-t border-slate-200 px-4 py-3 dark:border-slate-800">
            <div className="flex items-baseline justify-between">
              <span className="text-[13px] font-medium text-slate-500">% of target</span>
              <span className={clsx('text-2xl font-semibold tabular-nums', pctTone)}>{calc.pct == null ? '—' : `${calc.pct.toFixed(1)}%`}</span>
            </div>
            <div className="mt-2 h-2 overflow-hidden rounded-full bg-slate-100 dark:bg-slate-800"><div className={clsx('h-full rounded-full transition-all', barTone)} style={{ width: `${Math.min(100, calc.pct ?? 0)}%` }} /></div>
          </div>
          <div className="flex gap-2 border-t border-slate-200 bg-slate-50 p-3 dark:border-slate-800 dark:bg-slate-800/40">
            <Link to="/productivity-entries" className="btn-secondary flex-1">Cancel</Link>
            <button type="submit" className="btn-primary flex-1" disabled={save.isPending}>{save.isPending ? <Spinner /> : <Save className="h-4 w-4" />} {save.isPending ? 'Saving…' : 'Save'}</button>
          </div>
        </aside>
      </div>
    </form>
  )
}

function Section({ n, title, sub, children }: { n: number; title: string; sub: string; children: React.ReactNode }) {
  return (
    <section className="card overflow-visible">
      <header className="flex items-center gap-3 border-b border-slate-200 px-4 py-3 sm:px-5 dark:border-slate-800">
        <span className="flex h-7 w-7 shrink-0 items-center justify-center rounded-full bg-brand-600 text-xs font-semibold text-white">{n}</span>
        <div><h2 className="text-sm font-semibold text-brand-700 dark:text-white">{title}</h2><p className="text-xs text-slate-500">{sub}</p></div>
      </header>
      <div className="space-y-4 p-4 sm:p-5">{children}</div>
    </section>
  )
}

function F({ label, required, hint, children }: { label: string; required?: boolean; hint?: string; children: React.ReactNode }) {
  return (
    <div className="min-w-0">
      <label className="label">{label}{required && <span className="text-accent"> *</span>}{hint && <span className="ml-1 font-normal text-slate-400">({hint})</span>}</label>
      {children}
    </div>
  )
}

function Sum({ k, v, sub }: { k: string; v: React.ReactNode; sub?: string }) {
  return (
    <div className="flex items-baseline justify-between gap-3 px-4 py-2.5">
      <dt className="text-slate-500">{k}</dt>
      <dd className="text-right font-medium tabular-nums text-slate-900 dark:text-white">{v}{sub && <span className="block text-[11px] font-normal text-slate-400">{sub}</span>}</dd>
    </div>
  )
}
