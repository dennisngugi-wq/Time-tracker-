import { useState } from 'react'
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { Briefcase, Check, Repeat } from 'lucide-react'
import { api } from '../api/client'
import type { components } from '../api/schema'
import { Combobox } from './Combobox'
import { Field, Modal, Segmented, Spinner } from './ui'
import { useLookups } from './pickers'
import { useAuth } from '../lib/auth'

type Current = components['schemas']['CurrentTaskDto']
type Result = { current: Current; errors: string[] }

const hm = (s: number) => `${Math.floor(s / 3600)}:${String(Math.floor((s % 3600) / 60)).padStart(2, '0')}`
const clock = (iso: string) => new Date(iso).toLocaleTimeString([], { hour: '2-digit', minute: '2-digit', hour12: false })

/**
 * What I'm working on now (the same task as in the desktop app). It starts with yesterday's choice; Change saves the
 * part before and starts the new one; End day saves it now. If neither is pressed, the server saves it when the
 * computer is switched off.
 */
/** The running task at a glance: what, since when, how long. */
function Now({ open }: { open: NonNullable<Current['open']> }) {
  return (
    <div className="flex items-center gap-3 rounded-lg border border-brand-600/25 bg-brand-50 px-3 py-2.5 dark:bg-slate-800">
      <span className="h-2 w-2 shrink-0 animate-pulse rounded-full bg-emerald-500" />
      <div className="min-w-0 flex-1">
        <p className="truncate text-sm font-semibold text-slate-900 dark:text-white">{open.projectName ?? '—'}</p>
        <p className="truncate text-xs text-slate-600 dark:text-slate-300">{open.taskName ?? '—'} · {open.subtaskName ?? 'no subtask'}</p>
      </div>
      <div className="text-right">
        <p className="font-mono text-sm font-semibold tabular-nums text-slate-900 dark:text-white">{hm(open.workedSeconds)}</p>
        <p className="text-[11px] text-slate-500">since {clock(open.startUtc)}</p>
      </div>
    </div>
  )
}

type Pick = { projectId: number | ''; taskId: number | ''; subtaskId: number | '' }
const localHm = (iso: string) => { const d = new Date(iso); return `${String(d.getHours()).padStart(2, '0')}:${String(d.getMinutes()).padStart(2, '0')}` }

/** Project / task / subtask, type to search; picking a project with one task (or a task with one subtask) fills it in. */
function TaskPickers({ pick, setPick }: { pick: Pick; setPick: (p: Pick) => void }) {
  const { data: lookups } = useLookups()
  const project = lookups?.projects.find((p) => p.id === pick.projectId)
  const task = project?.tasks.find((t) => t.id === pick.taskId)
  return (
    <div className="grid gap-3 sm:grid-cols-3">
      <Field label="Project"><Combobox placeholder="-- Project --" value={pick.projectId}
        options={(lookups?.projects ?? []).map((p) => ({ value: p.id, label: p.name }))}
        onChange={(v) => { const p = lookups?.projects.find((x) => x.id === v); const t = p?.tasks.length === 1 ? p.tasks[0] : undefined
          setPick({ projectId: v === '' ? '' : Number(v), taskId: t?.id ?? '', subtaskId: t?.subtasks.length === 1 ? t.subtasks[0].id : '' }) }} /></Field>
      <Field label="Task"><Combobox placeholder={project ? '-- Task --' : 'Choose a project'} disabled={!project} value={pick.taskId}
        options={(project?.tasks ?? []).map((t) => ({ value: t.id, label: t.name, hint: t.unitType }))}
        onChange={(v) => { const t = project?.tasks.find((x) => x.id === v); setPick({ ...pick, taskId: v === '' ? '' : Number(v), subtaskId: t?.subtasks.length === 1 ? t.subtasks[0].id : '' }) }} /></Field>
      <Field label="Subtask"><Combobox placeholder={task ? '-- Subtask --' : 'Choose a task'} disabled={!task} value={pick.subtaskId}
        options={(task?.subtasks ?? []).map((s) => ({ value: s.id, label: s.name, hint: s.targetPerHour ? `target ${s.targetPerHour}/h` : undefined }))}
        onChange={(v) => setPick({ ...pick, subtaskId: v === '' ? '' : Number(v) })} /></Field>
    </div>
  )
}

/**
 * Correct a running (In progress) task that was set wrongly: project / task / subtask and when it started.
 * It is not split or saved - it stays In progress. Used from the PRS list and from Change.
 */
export function EditRunningTask({ taskId, initial, start, who, onClose }: { taskId: number; initial: Pick; start: string; who?: string; onClose: () => void }) {
  const qc = useQueryClient()
  const [pick, setPick] = useState<Pick>(initial)
  const [from] = useState(start)
  const [errors, setErrors] = useState<string[]>([])
  const save = useMutation({
    mutationFn: () => api.put<Result>(`/api/task/${taskId}`, { ...pick, startTime: null }),
    onSuccess: (r) => {
      if (r.errors.length) { setErrors(r.errors); return }
      qc.invalidateQueries({ queryKey: ['task'] }); qc.invalidateQueries({ queryKey: ['entries'] }); qc.invalidateQueries({ queryKey: ['today-me'] })
      onClose()
    },
    onError: (e: unknown) => setErrors([e instanceof Error ? e.message : 'The server could not do that right now.']),
  })
  return (
    <Modal open onClose={onClose} title={who ? `Edit task in progress · ${who}` : 'Edit task in progress'} wide overflowVisible
      footer={<><button className="btn-secondary" onClick={onClose}>Cancel</button>
        <button className="btn-primary" disabled={!pick.subtaskId || save.isPending} onClick={() => save.mutate()}>{save.isPending ? <Spinner /> : <Check className="h-4 w-4" />} Save changes</button></>}>
      <TaskPickers pick={pick} setPick={setPick} />
      <div className="mt-3 grid gap-3 sm:grid-cols-3">
        <Field label="Start time"><input className="input" disabled value={from} /></Field>
        <Field label="End time"><input className="input" disabled value="Now (in progress)" /></Field>
      </div>
      {errors.length > 0 && <div className="alert-error mt-3">{errors.map((e) => <p key={e}>{e}</p>)}</div>}
    </Modal>
  )
}

export function CurrentTask() {
  const { isAdmin } = useAuth()
  const qc = useQueryClient()
  const { data } = useQuery({ queryKey: ['task'], queryFn: () => api.get<Current>('/api/task'), refetchInterval: 30_000, enabled: !isAdmin })
  const [mode, setMode] = useState<'change' | 'end' | null>(null)
  // Change: "from now on" saves the part before and starts a new one; "fix" corrects the running task (wrong choice).
  const [how, setHow] = useState<'switch' | 'fix'>('switch')
  const [fixStart, setFixStart] = useState('') // shown read-only
  const [pick, setPick] = useState<{ projectId: number | ''; taskId: number | ''; subtaskId: number | '' }>({ projectId: '', taskId: '', subtaskId: '' })
  const [units, setUnits] = useState('')
  const [reason, setReason] = useState('')
  const [errors, setErrors] = useState<string[]>([])

  const run = useMutation({
    mutationFn: async (m: 'change' | 'end') => {
      if (m === 'change' && how === 'fix' && data?.open) return api.put<Result>(`/api/task/${data.open.id}`, { ...pick, startTime: null })
      const u = units.trim() === '' ? null : Number(units)
      if (u !== null && (Number.isNaN(u) || u < 0)) return { current: data!, errors: ['Units must be a number.'] } as Result
      if (m === 'end') return api.post<Result>('/api/task/end', { unitsCompleted: u, lowReason: reason.trim() || null })
      const q = new URLSearchParams()
      if (u !== null) q.set('units', String(u))
      if (reason.trim()) q.set('reason', reason.trim())
      return api.post<Result>(`/api/task/start${q.size ? `?${q}` : ''}`, pick)
    },
    onSuccess: (r) => {
      if (r.errors.length) { setErrors(r.errors); return }
      qc.setQueryData(['task'], r.current)
      qc.invalidateQueries({ queryKey: ['entries'] })
      setMode(null); setUnits(''); setReason(''); setErrors([])
    },
    onError: (e: unknown) => setErrors([e instanceof Error ? e.message : 'The server could not do that right now.']),
  })

  if (isAdmin || !data) return null
  const open = data.open
  const openChange = () => {
    setPick({ projectId: open?.projectId ?? '', taskId: open?.taskId ?? '', subtaskId: open?.subtaskId ?? '' })
    setFixStart(open ? localHm(open.startUtc) : ''); setHow('switch')
    setErrors([]); setMode('change')
  }
  const inputs = (
    <div className="grid gap-3 sm:grid-cols-2">
      <Field label="Units"><input className="input" inputMode="decimal" value={units} onChange={(e) => setUnits(e.target.value)} placeholder={open?.unitType === 'Hour' ? 'Hours worked' : '0'} /></Field>
      <Field label="Reason (if below target)"><input className="input" value={reason} onChange={(e) => setReason(e.target.value)} /></Field>
    </div>
  )
  const errorBox = errors.length > 0 && <div className="alert-error mt-3">{errors.map((e) => <p key={e}>{e}</p>)}</div>

  return (
    <div className="rounded-lg bg-white p-3 shadow-sm ring-1 ring-slate-200 dark:bg-slate-900 dark:ring-slate-800">
      <div className="flex items-center gap-2 text-[11px] font-semibold uppercase tracking-wide text-slate-500">
        <Briefcase className="h-3.5 w-3.5" /> Current task
        <span className="ml-auto font-normal normal-case">{open ? `since ${clock(open.startUtc)} · ${hm(open.workedSeconds)} on it` : 'Not started'}</span>
      </div>
      <p className="mt-1.5 text-sm font-medium leading-snug text-slate-900 dark:text-white">{open?.projectName ?? '—'}</p>
      <p className="text-xs text-slate-500">{open ? `${open.taskName ?? '—'} · ${open.subtaskName ?? 'choose a subtask'}` : ''}</p>
      <div className="mt-2.5 flex gap-2">
        <button className="btn-secondary flex-1 py-1.5 text-xs" onClick={openChange}><Repeat className="h-3.5 w-3.5" /> {open ? 'Change' : 'Start'}</button>
        {open && <button className="btn-primary flex-1 py-1.5 text-xs" onClick={() => { setErrors([]); setMode('end') }}><Check className="h-3.5 w-3.5" /> End day</button>}
      </div>

      <Modal open={mode === 'change'} onClose={() => setMode(null)} title={open ? 'Change task' : 'Start task'} wide overflowVisible
        footer={<><button className="btn-secondary" onClick={() => setMode(null)}>Cancel</button>
          <button className="btn-primary" disabled={!pick.subtaskId || (how === 'switch' && pick.subtaskId === open?.subtaskId) || run.isPending} onClick={() => run.mutate('change')}>
            {run.isPending ? <Spinner /> : how === 'fix' ? <Check className="h-4 w-4" /> : <Repeat className="h-4 w-4" />} {!open ? 'Start' : how === 'fix' ? 'Save changes' : 'Change task'}</button></>}>
        {open && <Now open={open} />}
        {open && <div className="mt-4"><Segmented value={how} onChange={setHow} options={[
          { value: 'switch', label: 'From now on' }, { value: 'fix', label: 'Fix this task' }]} /></div>}
        <h3 className="mb-2 mt-4 text-xs font-semibold uppercase tracking-wide text-slate-500">{!open ? 'Work on' : how === 'fix' ? 'Correct to' : 'Change to'}</h3>
        <TaskPickers pick={pick} setPick={setPick} />
        {open && how === 'fix' && <div className="mt-3 grid gap-3 sm:grid-cols-3">
          <Field label="Start time"><input className="input" disabled value={fixStart} /></Field>
          <Field label="End time"><input className="input" disabled value="Now (in progress)" /></Field>
        </div>}
        {open && how === 'switch' && <>
          <h3 className="mb-2 mt-5 text-xs font-semibold uppercase tracking-wide text-slate-500">Saved to your PRS: {clock(open.startUtc)} – now · {hm(open.workedSeconds)}</h3>
          <div className="rounded-lg bg-slate-50 p-3 dark:bg-slate-800/60">{inputs}</div>
        </>}
        {errorBox}
      </Modal>

      <Modal open={mode === 'end'} onClose={() => setMode(null)} title="End day" overflowVisible
        footer={<><button className="btn-secondary" onClick={() => setMode(null)}>Cancel</button>
          <button className="btn-primary" disabled={run.isPending} onClick={() => run.mutate('end')}>{run.isPending ? <Spinner /> : <Check className="h-4 w-4" />} Save to PRS</button></>}>
        {open && <Now open={open} />}
        <div className="mt-4 rounded-lg bg-slate-50 p-3 dark:bg-slate-800/60">{inputs}</div>
        {errorBox}
      </Modal>
    </div>
  )
}
