import { useState } from 'react'
import { Link, useNavigate } from 'react-router-dom'
import { keepPreviousData, useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { ArrowDown, ArrowUp, Ban, Check, Pencil, PlusCircle, RotateCcw, Trash2, X } from 'lucide-react'
import { api, type Entry, type EntryList } from '../api/client'
import { EditRunningTask } from '../components/CurrentTask'
import { Combobox } from '../components/Combobox'
import { DatePicker } from '../components/DatePicker'
import { useLookups } from '../components/pickers'
import { Badge, Confirm, Empty, ErrorState, Field, Loading, Modal, PctBar, StatusBadge, clsx, useToast, Spinner } from '../components/ui'
import { useAuth } from '../lib/auth'
import { fmtNum, fmtPct } from '../lib/format'
import { exportPdf } from '../lib/pdf'
import { Pager, SearchPanel, useLiveSearch } from '../components/pmp'
import { PdfIcon, ExcelIcon } from '../components/FileIcons'

type Filters = { code: string; q: string; from: string; to: string; projectId: number | ''; taskId: number | ''; status: string }
const blank = (approvals: boolean): Filters => ({ code: '', q: '', from: '', to: '', projectId: '', taskId: '', status: approvals ? 'Pending' : '' })

const hms = (mins: number) => `${String(Math.floor(mins / 60)).padStart(2, '0')}:${String(mins % 60).padStart(2, '0')}:00`
const dmy = (d: string) => `${d.slice(8, 10)}/${d.slice(5, 7)}/${d.slice(0, 4)}`

/** The PMP "Manage Productivity Entry" grid: same search fields and the same 11 columns, done properly. */
export function EntriesTable({ mode = 'all' }: { mode?: 'all' | 'approvals' }) {
  const approvals = mode === 'approvals'
  const { me, isSupervisor, can } = useAuth()
  const toast = useToast()
  const qc = useQueryClient()
  const nav = useNavigate()
  const { data: lookups } = useLookups()
  const [draft, setDraft] = useState<Filters>(blank(approvals))
  const [f, setF] = useState<Filters>(blank(approvals))
  const [page, setPage] = useState(1)
  const [pageSize, setPageSize] = useState(25)
  const [sort, setSort] = useState('-workDate')
  const [selected, setSelected] = useState<number[]>([])
  const [open, setOpen] = useState<Entry | null>(null)
  const [del, setDel] = useState<Entry | null>(null)
  const [reject, setReject] = useState<number[] | null>(null)
  const [note, setNote] = useState('')

  const params = { code: f.code, q: f.q, from: f.from, to: f.to, projectId: f.projectId, taskId: f.taskId, status: f.status, sort, page, pageSize }
  const { data, isLoading, error } = useQuery({ queryKey: ['entries', params], queryFn: () => api.get<EntryList>('/api/entries', params), placeholderData: keepPreviousData })
  const project = lookups?.projects.find((p) => p.id === draft.projectId)
  const search = (e?: React.FormEvent) => { e?.preventDefault(); setF(draft); setPage(1); setSelected([]) }
  const reset = () => { setDraft(blank(approvals)); setF(blank(approvals)); setPage(1) }
  useLiveSearch(draft, () => search(), ['code', 'q'])

  const invalidate = () => ['entries', 'pending-count', 'dashboard'].forEach((k) => qc.invalidateQueries({ queryKey: [k] }))
  const review = useMutation({
    mutationFn: (b: { ids: number[]; action: 'Approve' | 'Reject'; note?: string }) => api.post<{ updated: number }>('/api/entries/review', b),
    onSuccess: (r, v) => { toast.success(`${r.updated} ${r.updated === 1 ? 'entry' : 'entries'} ${v.action === 'Approve' ? 'approved' : 'rejected'}`); setSelected([]); setReject(null); setNote(''); setOpen(null); invalidate() },
    onError: toast.error,
  })
  const remove = useMutation({
    mutationFn: (id: number) => api.del(`/api/entries/${id}`),
    onSuccess: () => { toast.success('Entry deleted'); setDel(null); setOpen(null); invalidate() },
    onError: toast.error,
  })

  const RowActions = ({ e }: { e: Entry }) => (
    <span className="flex items-center gap-0.5">
      {reviewable(e) && <>
        <button className="rounded p-1 text-emerald-600 hover:bg-emerald-50" title="Approve" aria-label="Approve entry" onClick={() => review.mutate({ ids: [e.id], action: 'Approve' })}><Check className="h-4 w-4" /></button>
        <button className="rounded p-1 text-amber-600 hover:bg-amber-50" title="Reject" aria-label="Reject entry" onClick={() => setReject([e.id])}><Ban className="h-4 w-4" /></button>
      </>}
      {canFix(e) && <button className="rounded p-1 text-brand-600 dark:text-sky-400 hover:bg-brand-50" title="Edit task in progress" aria-label="Edit task in progress" onClick={(ev) => { ev.stopPropagation(); setFix(e) }}><Pencil className="h-3.5 w-3.5" /></button>}
      {canEdit(e) && <>
        <button className="rounded p-1 text-brand-600 dark:text-sky-400 hover:bg-brand-50" title="Update" aria-label="Update entry" onClick={() => nav(`/productivity-entries/${e.id}/update`)}><Pencil className="h-3.5 w-3.5" /></button>
        <button className="rounded p-1 text-accent hover:bg-red-50" title="Delete" aria-label="Delete entry" onClick={() => setDel(e)}><X className="h-4 w-4" /></button>
      </>}
    </span>
  )

  const cols: [string, string, boolean?][] = [
    ['projectName', 'Project Name'], ['taskName', 'Task Name'], ['subtaskName', 'SubTask Name'], ['employeeName', 'Employee Name'],
    ['employeeCode', 'Employee ID'], ['unitType', 'Unit Type'], ['unitsCompleted', 'Units Completed', true], ['startTime', 'Start Time'],
    ['endTime', 'End Time'], ['durationMinutes', 'Duration'], ['workDate', 'Date'],
  ]

  const pdf = async () => {
    try {
      const all = await api.get<Entry[]>('/api/entries', { ...params, page: undefined, pageSize: undefined, format: 'all' })
      await exportPdf({
        title: approvals ? 'Entries waiting for approval' : 'Productivity Entries', fileName: `productivity-entries-${new Date().toISOString().slice(0, 10)}.pdf`,
        subtitle: [f.from && `From ${dmy(f.from)}`, f.to && `To ${dmy(f.to)}`, f.code && `Employee ${f.code}`, f.q && `Name "${f.q}"`].filter(Boolean).join('  ') || 'All entries',
        headers: cols.map((c) => c[1]),
        rows: all.map((e) => [e.projectName, e.taskName, e.subtaskName, e.employeeName, e.employeeCode, e.unitType, e.unitsCompleted, e.startTime, e.endTime, hms(e.durationMinutes), dmy(e.workDate)]),
      })
      if (all.length >= 5000) toast.info('PDF limited to the first 5,000 rows. Use Excel for everything.')
    } catch (e) { toast.error(e) }
  }

  const items = data?.page.items ?? []
  const total = data?.page.total ?? 0
  const reviewable = (e: Entry) => can('ApproveProductivity') && e.employeeId !== me?.id && e.status === 'Pending'
  // In progress rows are today's running work (not an entry yet): changed with Change / End day, not edited here.
  // Only admins may edit or delete saved productivity.
  const canEdit = (e: Entry) => e.status !== 'InProgress' && me?.role === 'Admin'
  // A task in progress can be corrected (wrong project / task / subtask or start time), not deleted.
  const canFix = (e: Entry) => e.status === 'InProgress' && (e.employeeId === me?.id || can('CreateForOthers'))
  const [fix, setFix] = useState<Entry | null>(null)
  const reviewableItems = items.filter(reviewable)
  const allChecked = reviewableItems.length > 0 && reviewableItems.every((e) => selected.includes(e.id))
  const showChecks = can('ApproveProductivity') && approvals


  return (
    <>
      {/* ---------- Search panel (same fields as PMP + date range) ---------- */}
      <SearchPanel onSubmit={() => search()} buttons={<button type="button" className="btn-secondary" onClick={reset}><RotateCcw className="h-4 w-4" /> Reset</button>} exports={<>
            <button type="button" className="btn-secondary" onClick={() => api.download('/api/entries', { ...params, page: undefined, pageSize: undefined }, 'xlsx')}><ExcelIcon /> Excel</button>
            <button type="button" className="btn-secondary" onClick={() => pdf()}><PdfIcon /> PDF</button>
          </>}>
          {isSupervisor && <Field label="Employee Id"><input className="input" placeholder="e.g. NBO2041" value={draft.code} onChange={(e) => setDraft({ ...draft, code: e.target.value })} /></Field>}
          {isSupervisor && <Field label="Employee Name"><input className="input" placeholder="Given or family name" value={draft.q} onChange={(e) => setDraft({ ...draft, q: e.target.value })} /></Field>}
          <Field label="Date from"><DatePicker value={draft.from} onChange={(v) => setDraft({ ...draft, from: v })} /></Field>
          <Field label="Date to"><DatePicker value={draft.to} onChange={(v) => setDraft({ ...draft, to: v })} /></Field>
          <Field label="Project Name">
            <Combobox allowClear placeholder="-- Project --" value={draft.projectId}
              options={(lookups?.projects ?? []).map((p) => ({ value: p.id, label: p.name }))}
              onChange={(v) => setDraft({ ...draft, projectId: v === '' ? '' : Number(v), taskId: '' })} />
          </Field>
          <Field label="Task">
            <Combobox allowClear placeholder={project ? '-- Task --' : 'Choose a project first'} disabled={!project} value={draft.taskId}
              options={(project?.tasks ?? []).map((t) => ({ value: t.id, label: t.name, hint: t.unitType }))}
              onChange={(v) => setDraft({ ...draft, taskId: v === '' ? '' : Number(v) })} />
          </Field>
          {!approvals && (
            <Field label="Status">
              <select className="input" value={draft.status} onChange={(e) => setDraft({ ...draft, status: e.target.value })}>
                <option value="">Any</option><option>Approved</option><option>Pending</option><option>Rejected</option>
              </select>
            </Field>
          )}
      </SearchPanel>

      {/* ---------- Grid ---------- */}
      <section className="card overflow-clip">
        <header className="flex flex-wrap items-center gap-3 border-b border-slate-100 dark:border-slate-800 px-4 py-3">
          <h2 className="text-lg font-semibold text-slate-900 dark:text-white">{approvals ? 'Entries Waiting for Approval' : 'Manage Productivity Entry'}</h2>
          {data && <span className="text-sm text-slate-500">Work hours <b className="text-slate-800 dark:text-slate-200">{fmtNum(data.totals.workHours, 1)}</b> · Units <b className="text-slate-800 dark:text-slate-200">{fmtNum(data.totals.units, 0)}</b> · % of target <b className="text-slate-800 dark:text-slate-200">{fmtPct(data.totals.percentOfTarget)}</b></span>}
          {selected.length > 0 && (
            <div className="ml-auto flex gap-2">
              <button className="btn-primary py-1.5" onClick={() => review.mutate({ ids: selected, action: 'Approve' })} disabled={review.isPending}>{review.isPending ? <Spinner /> : <Check className="h-4 w-4" />} Approve {selected.length}</button>
              <button className="btn-secondary py-1.5" onClick={() => setReject(selected)}><X className="h-4 w-4" /> Reject</button>
            </div>
          )}
        </header>
        <Pager page={page} pageSize={pageSize} total={total} onPage={setPage} onPageSize={(n) => { setPageSize(n); setPage(1) }} />

        {error ? <ErrorState error={error} /> : (<>
          {/* phones: one card per entry */}
          <ul className="divide-y divide-slate-100 md:hidden dark:divide-slate-800">
            {isLoading && <li><Loading rows={5} /></li>}
            {!isLoading && items.length === 0 && <li><Empty title={approvals ? 'Nothing waiting for approval.' : 'No results found.'} /></li>}
            {items.map((e) => (
              <li key={e.id} className="space-y-1.5 px-4 py-3" onClick={() => setOpen(e)}>
                <div className="flex items-start justify-between gap-2">
                  <div className="min-w-0">
                    <p className="font-semibold text-slate-900 dark:text-white">{e.employeeName} <span className="text-xs font-normal text-slate-500">{e.employeeCode}</span></p>
                    <p className="truncate text-xs text-slate-500">{e.projectName}</p>
                  </div>
                  <span className="shrink-0 text-xs tabular-nums text-slate-500">{dmy(e.workDate)}</span>
                </div>
                <p className="text-[13px] text-slate-700 dark:text-slate-300">{e.taskName} · {e.subtaskName}</p>
                <div className="flex flex-wrap items-center gap-x-3 gap-y-1 text-xs text-slate-600 dark:text-slate-300">
                  <span className="tabular-nums">{e.startTime.slice(0, 5)}–{e.endTime.slice(0, 5)} ({hms(e.durationMinutes).slice(0, 5)})</span>
                  <span className="font-semibold tabular-nums">{fmtNum(e.unitsCompleted)} {e.unitType}</span>
                  {e.status !== 'Approved' && <StatusBadge status={e.status} />}
                  <span className="ml-auto" onClick={(ev) => ev.stopPropagation()}><RowActions e={e} /></span>
                </div>
              </li>
            ))}
          </ul>
          <div className="table-frame hidden md:block">
            <table className="data-table">
              <thead>
                <tr>
                  {showChecks && <th className="w-8"><input type="checkbox" aria-label="Select all" checked={allChecked} onChange={() => setSelected(allChecked ? [] : reviewableItems.map((e) => e.id))} /></th>}
                  <th className="w-24">Actions</th>
                  {cols.map(([k, label, right]) => {
                    const active = sort.replace('-', '') === k
                    return (
                      <th key={k} onClick={() => setSort(active && sort.startsWith('-') ? k : `-${k}`)}
                        data-sortable="" className={clsx('whitespace-nowrap', right && '!text-right')}>
                        <span className="inline-flex items-center gap-1">{label}{active && (sort.startsWith('-') ? <ArrowDown className="h-3 w-3" /> : <ArrowUp className="h-3 w-3" />)}</span>
                      </th>
                    )
                  })}
                </tr>
              </thead>
              <tbody>
                {isLoading && <tr><td colSpan={cols.length + 1 + (showChecks ? 1 : 0)} className="p-0"><Loading rows={8} /></td></tr>}
                {!isLoading && items.length === 0 && (
                  <tr><td colSpan={cols.length + 1 + (showChecks ? 1 : 0)} className="p-0">
                    <Empty title={approvals ? 'Nothing waiting for approval.' : 'No results found.'}
                      action={!approvals && (isSupervisor || me?.allowSelfEntry) && <Link to="/productivity-entries/create" className="btn-primary"><PlusCircle className="h-4 w-4" /> Create Productivity Entry</Link>} />
                  </td></tr>
                )}
                {items.map((e) => (
                  <tr key={e.id} onClick={() => setOpen(e)}
                    className={clsx('cursor-pointer', selected.includes(e.id) && '!bg-brand-100/60')}>
                    {showChecks && <td className="px-3 py-2" onClick={(ev) => ev.stopPropagation()}>{reviewable(e) && <input type="checkbox" aria-label="Select entry" checked={selected.includes(e.id)} onChange={() => setSelected((s) => s.includes(e.id) ? s.filter((x) => x !== e.id) : [...s, e.id])} />}</td>}
                    <td className="px-2 py-2" onClick={(ev) => ev.stopPropagation()}><RowActions e={e} /></td>
                    <td className="max-w-[240px] px-3 py-2"><span className="line-clamp-2" title={e.projectName}>{e.projectName}</span></td>
                    <td className="px-3 py-2">{e.taskName}</td>
                    <td className="px-3 py-2">{e.subtaskName}</td>
                    <td className="whitespace-nowrap px-3 py-2 font-medium text-slate-900 dark:text-white">{e.employeeName}{e.status !== 'Approved' && <Badge tone={e.status === 'Pending' ? 'amber' : 'red'} className="ml-1.5">{e.status}</Badge>}</td>
                    <td className="whitespace-nowrap px-3 py-2 tabular-nums">{e.employeeCode}</td>
                    <td className="px-3 py-2">{e.unitType}</td>
                    <td className="px-3 py-2 text-right tabular-nums">{fmtNum(e.unitsCompleted)}</td>
                    <td className="px-3 py-2 tabular-nums">{e.startTime}</td>
                    <td className="px-3 py-2 tabular-nums">{e.endTime}</td>
                    <td className="px-3 py-2 tabular-nums">{hms(e.durationMinutes)}</td>
                    <td className="whitespace-nowrap px-3 py-2 tabular-nums">{dmy(e.workDate)}</td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        </>)}
        {total > 0 && <Pager page={page} pageSize={pageSize} total={total} onPage={setPage} bottom />}
      </section>

      {fix && <EditRunningTask taskId={-fix.id} who={fix.employeeId === me?.id ? undefined : fix.employeeName}
        initial={{ projectId: fix.projectId, taskId: fix.taskId, subtaskId: fix.subtaskId }} start={fix.startTime.slice(0, 5)}
        onClose={() => { setFix(null); invalidate() }} />}
      {/* ---------- Entry details ---------- */}
      <Modal open={!!open} onClose={() => setOpen(null)} title="Productivity entry" wide footer={open && <>
        {reviewable(open) && <>
          <button className="btn-secondary" onClick={() => setReject([open.id])}><X className="h-4 w-4" /> Reject</button>
          <button className="btn-primary" onClick={() => review.mutate({ ids: [open.id], action: 'Approve' })}><Check className="h-4 w-4" /> Approve</button>
        </>}
        {canFix(open) && <button className="btn-primary" onClick={() => { setFix(open); setOpen(null) }}><Pencil className="h-4 w-4" /> Edit</button>}
        {canEdit(open) && <>
          <button className="btn-secondary text-accent" onClick={() => setDel(open)}><Trash2 className="h-4 w-4" /> Delete</button>
          <button className="btn-primary" onClick={() => nav(`/productivity-entries/${open.id}/update`)}><Pencil className="h-4 w-4" /> Edit</button>
        </>}
      </>}>
        {open && (
          <dl className="grid gap-x-6 gap-y-3 text-sm sm:grid-cols-2">
            {([
              ['Project Name', open.projectName], ['Task Name', open.taskName], ['SubTask Name', open.subtaskName],
              ['Employee', `${open.employeeName} (${open.employeeCode})`], ['Date', dmy(open.workDate)],
              ['Start – End', `${open.startTime} – ${open.endTime}`], ['Duration', hms(open.durationMinutes)],
              ['Break / Typing practice', `${open.breakMinutes} min / ${open.typingPracticeMinutes} min`],
              ['Unit Type', open.unitType], ['Units Completed', fmtNum(open.unitsCompleted)],
              ['Target Productivity (per hour)', open.targetPerHour ?? '—'], ['Units per hour', fmtNum(open.unitsPerHour, 1)],
              ['Reason For Low Productivity', open.lowReason ?? '—'], ['Entered by', open.createdBy ?? '—'],
            ] as [string, React.ReactNode][]).map(([k, v]) => (
              <div key={k}><dt className="text-xs font-semibold text-slate-500">{k}</dt><dd className="mt-0.5 text-slate-900 dark:text-slate-100">{v}</dd></div>
            ))}
            <div><dt className="text-xs font-semibold text-slate-500">% of target</dt><dd className="mt-1"><PctBar value={open.percentOfTarget} /></dd></div>
            <div><dt className="text-xs font-semibold text-slate-500">Status</dt><dd className="mt-1"><StatusBadge status={open.status} />{open.reviewNote && <span className="ml-2 text-xs text-slate-500">{open.reviewNote}</span>}</dd></div>
          </dl>
        )}
      </Modal>

      <Confirm open={!!del} title="Delete this entry?" danger confirmLabel="Delete entry" busy={remove.isPending}
        message={del && <>This removes {del.employeeName}'s entry for <b>{del.taskName}</b> on {dmy(del.workDate)}. The deletion is recorded in the audit log.</>}
        onConfirm={() => del && remove.mutate(del.id)} onClose={() => setDel(null)} />
      <Confirm open={!!reject} title={`Reject ${reject?.length ?? 0} ${reject?.length === 1 ? 'entry' : 'entries'}?`} confirmLabel="Reject" danger busy={review.isPending}
        message="The employee will see your reason and can correct and resubmit."
        onConfirm={() => reject && review.mutate({ ids: reject, action: 'Reject', note })} onClose={() => setReject(null)}>
        <textarea className="input mt-3" rows={3} placeholder="Reason (required)" value={note} onChange={(e) => setNote(e.target.value)} />
      </Confirm>
    </>
  )
}

export default function EntriesPage() {
  return <EntriesTable />
}

export function ApprovalsPage() {
  return <EntriesTable mode="approvals" />
}
