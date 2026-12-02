import { useState } from 'react'
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { CalendarX, UserPlus } from 'lucide-react'
import { api, EMPLOYMENT_TONE, EMPLOYMENT_TYPES, type Assignment } from '../api/client'
import { EmployeePicker, useLookups } from '../components/pickers'
import { Badge, Confirm, ErrorState, Field, Modal, Spinner, useToast } from '../components/ui'
import { Combobox } from '../components/Combobox'
import { DatePicker } from '../components/DatePicker'
import { Pager, Panel, PmpTable, SearchPanel, paginate } from '../components/pmp'
import { exportPdf } from '../lib/pdf'
import { fmtDate, today } from '../lib/format'
import { PdfIcon, ExcelIcon } from '../components/FileIcons'

export default function AssignmentsPage() {
  const qc = useQueryClient()
  const toast = useToast()
  const { data: lookups } = useLookups()
  const [projectId, setProjectId] = useState('')
  const [showAll, setShowAll] = useState(false)
  const [etype, setEtype] = useState('')
  const [open, setOpen] = useState(false)
  const [ending, setEnding] = useState<Assignment | null>(null)
  const [endDate, setEndDate] = useState(today())
  const [form, setForm] = useState({ employeeIds: [] as number[], projectId: '', taskId: '', startDate: today(), endDate: '' })

  const params = { projectId, currentOnly: !showAll }
  const { data, isLoading, error } = useQuery({ queryKey: ['assignments', params], queryFn: () => api.get<Assignment[]>('/api/assignments', params) })
  const assignProject = lookups?.projects.find((p) => String(p.id) === form.projectId)

  const assign = useMutation({
    mutationFn: () => api.post<{ created: number; skipped: string[] }>('/api/assignments', {
      employeeIds: form.employeeIds, projectId: Number(form.projectId), taskId: form.taskId ? Number(form.taskId) : null,
      startDate: form.startDate, endDate: form.endDate || null,
    }),
    onSuccess: (r) => {
      toast.success(`${r.created} ${r.created === 1 ? 'person' : 'people'} assigned`, r.skipped)
      setOpen(false)
      setForm({ employeeIds: [], projectId: '', taskId: '', startDate: today(), endDate: '' })
      qc.invalidateQueries({ queryKey: ['assignments'] })
      qc.invalidateQueries({ queryKey: ['projects'] })
    },
    onError: toast.error,
  })
  const end = useMutation({
    mutationFn: (a: Assignment) => api.post(`/api/assignments/${a.id}/end`, { endDate }),
    onSuccess: () => { toast.success('Assignment ended'); setEnding(null); qc.invalidateQueries({ queryKey: ['assignments'] }) },
    onError: toast.error,
  })


  const [page, setPage] = useState(1)
  const rows = (data ?? []).filter((a) => !etype || (etype === 'none' ? !a.employmentType : a.employmentType === etype))
  return (
    <>
      <SearchPanel onSubmit={() => setPage(1)}
        exports={<>
          <button type="button" className="btn-secondary" onClick={() => api.download('/api/assignments', params, 'xlsx')}><ExcelIcon /> Excel</button>
          <button type="button" className="btn-secondary" disabled={!rows.length} onClick={() => exportPdf({ title: 'Project assignments', fileName: 'assignments.pdf', landscape: false,
            headers: ['Employee ID', 'Employee Name', 'Type', 'Project', 'Task', 'From', 'To'], rows: rows.map((a) => [a.employeeCode, a.employeeName, a.employmentType, a.projectName, a.taskName ?? 'All tasks', fmtDate(a.startDate), a.endDate ? fmtDate(a.endDate) : 'Ongoing']) })}>
            <PdfIcon /> PDF</button>
        </>}>
        <Field label="Project Name"><Combobox allowClear placeholder="All projects" value={projectId === '' ? '' : Number(projectId)}
          options={(lookups?.projects ?? []).filter((p) => !p.isInternal).map((p) => ({ value: p.id, label: p.name }))} onChange={(v) => { setProjectId(v === '' ? '' : String(v)); setPage(1) }} /></Field>
        <Field label="Type"><select className="input" value={etype} onChange={(e) => { setEtype(e.target.value); setPage(1) }}>
          <option value="">All types</option>{EMPLOYMENT_TYPES.map((t) => <option key={t}>{t}</option>)}<option value="none">Not set</option></select></Field>
        <Field label="Show"><select className="input" value={showAll ? 'all' : 'current'} onChange={(e) => setShowAll(e.target.value === 'all')}>
          <option value="current">Current assignments</option><option value="all">Include ended assignments</option></select></Field>
      </SearchPanel>
      <Panel title="Project Assignments" subtitle="Employees only see projects they are assigned to (plus Company Downtime)." pad={false}
        actions={<button className="btn-primary" onClick={() => setOpen(true)}><UserPlus className="h-4 w-4" /> Assign Employees</button>}>
        {error ? <ErrorState error={error} /> : (
          <>
            <Pager page={page} pageSize={25} total={rows.length} onPage={setPage} />
            <PmpTable<Assignment> loading={isLoading} rows={paginate(rows, page, 25)} rowKey={(a) => a.id} empty="No assignments yet." cols={[
              { key: 'p', header: 'Project Name', render: (a) => <span className="line-clamp-1 max-w-[280px]" title={a.projectName}>{a.projectName}</span> },
              { key: 't', header: 'Task Name', render: (a) => a.taskName ?? <span className="text-slate-400">All tasks</span> },
              { key: 'n', header: 'Employee Name', render: (a) => <span className="font-medium">{a.employeeName}</span> },
              { key: 'c', header: 'Employee ID', render: (a) => a.employeeCode },
              { key: 'ty', header: 'Type', render: (a) => a.employmentType ? <Badge tone={EMPLOYMENT_TONE[a.employmentType]}>{a.employmentType}</Badge> : <span className="text-slate-400">—</span> },
              { key: 'f', header: 'From', render: (a) => fmtDate(a.startDate) },
              { key: 'to', header: 'To', render: (a) => a.endDate ? fmtDate(a.endDate) : <Badge tone="green">Ongoing</Badge> },
              { key: 'b', header: 'Assigned By', render: (a) => a.assignedBy ?? '—' },
              { key: 'x', header: '', align: 'right', render: (a) => !a.endDate && <button className="btn-ghost py-1 text-xs" onClick={() => { setEnding(a); setEndDate(today()) }}><CalendarX className="h-3.5 w-3.5" /> End</button> },
            ]} />
            {rows.length > 0 && <Pager page={page} pageSize={25} total={rows.length} onPage={setPage} bottom />}
          </>
        )}
      </Panel>

      <Modal open={open} onClose={() => setOpen(false)} title="Assign employees to a project" wide overflowVisible footer={<>
        <button className="btn-secondary" onClick={() => setOpen(false)}>Cancel</button>
        <button className="btn-primary" disabled={!form.employeeIds.length || !form.projectId || assign.isPending} onClick={() => assign.mutate()}>
          {assign.isPending && <Spinner />} Assign {form.employeeIds.length || ''} {form.employeeIds.length === 1 ? 'employee' : 'employees'}
        </button>
      </>}>
        <div className="grid gap-4 sm:grid-cols-2">
          <Field label="Employees *" className="sm:col-span-2"><EmployeePicker multiple employees={lookups?.employees ?? []} value={form.employeeIds} onChange={(v) => setForm((x) => ({ ...x, employeeIds: v }))} /></Field>
          <Field label="Project *"><Combobox placeholder="Search project…" value={form.projectId === '' ? '' : Number(form.projectId)}
            options={(lookups?.projects ?? []).filter((p) => !p.isInternal).map((p) => ({ value: p.id, label: p.name }))}
            onChange={(v) => setForm((x) => ({ ...x, projectId: v === '' ? '' : String(v), taskId: '' }))} /></Field>
          <Field label="Task" hint="Empty = all tasks in the project."><Combobox allowClear disabled={!assignProject}
            placeholder={assignProject ? 'All tasks' : 'Select a project first'} value={form.taskId === '' ? '' : Number(form.taskId)}
            options={(assignProject?.tasks ?? []).map((t) => ({ value: t.id, label: t.name, hint: t.unitType }))}
            onChange={(v) => setForm((x) => ({ ...x, taskId: v === '' ? '' : String(v) }))} /></Field>
          <Field label="Start date *"><DatePicker value={form.startDate} onChange={(v) => setForm((x) => ({ ...x, startDate: v }))} /></Field>
          <Field label="End date" hint="Optional"><DatePicker min={form.startDate} value={form.endDate} onChange={(v) => setForm((x) => ({ ...x, endDate: v }))} /></Field>
        </div>
      </Modal>

      <Confirm open={!!ending} title="End assignment" confirmLabel="End assignment" busy={end.isPending}
        message={ending && <>{ending.employeeName} will no longer be assigned to <b>{ending.projectName}</b> after this date. Past entries are kept.</>}
        onConfirm={() => ending && end.mutate(ending)} onClose={() => setEnding(null)}>
        <Field label="Last day" className="mt-3"><DatePicker value={endDate} onChange={(v) => setEndDate(v)} /></Field>
      </Confirm>
    </>
  )
}
