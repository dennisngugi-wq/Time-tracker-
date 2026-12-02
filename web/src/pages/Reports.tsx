import { useState } from 'react'
import { useSearchParams } from 'react-router-dom'
import { useQuery } from '@tanstack/react-query'
import { RotateCcw } from 'lucide-react'
import { api, type ReportRow } from '../api/client'
import { ChartCard } from '../components/ChartCard'
import { ChartDeck } from '../components/ChartDeck'
import { Combobox } from '../components/Combobox'
import { MultiSelect } from '../components/MultiSelect'
import { DatePicker } from '../components/DatePicker'
import { Panel, PmpTable, SearchPanel, StatTile, useLiveSearch } from '../components/pmp'
import { useLookups } from '../components/pickers'
import { ErrorState, Field, PctBar } from '../components/ui'
import { useAuth } from '../lib/auth'
import { fmtNum, startOfMonth, today } from '../lib/format'
import { exportPdf } from '../lib/pdf'
import { PdfIcon, ExcelIcon } from '../components/FileIcons'

type GroupBy = 'Employee' | 'Project' | 'Task' | 'Subtask' | 'Date' | 'Supervisor'
type Metric = 'workHours' | 'units' | 'percentOfTarget'
type Filters = { from: string; to: string; projectIds: number[]; client: string; taskId: number | ''; employeeId: number | ''; department: string; groupBy: GroupBy }
const METRIC: Record<Metric, { name: string; fmt: (v: number) => string }> = {
  workHours: { name: 'Hours of production', fmt: (v) => fmtNum(v, 1) },
  units: { name: 'Units completed', fmt: (v) => fmtNum(v, 0) },
  percentOfTarget: { name: '% of target', fmt: (v) => `${Math.round(v)}%` },
}

export default function ReportsPage() {
  const { isSupervisor } = useAuth()
  const { data: lookups } = useLookups()
  // Deep-linked from an employee's own page, e.g. "see their last month" - ?employeeId=123&from=...&to=...
  const [sp] = useSearchParams()
  const linkedEmployeeId = sp.get('employeeId')
  const init: Filters = {
    from: sp.get('from') || startOfMonth(), to: sp.get('to') || today(), projectIds: [], client: '',
    taskId: '', employeeId: linkedEmployeeId ? Number(linkedEmployeeId) : '', department: '', groupBy: linkedEmployeeId ? 'Date' : isSupervisor ? 'Employee' : 'Date',
  }
  const [draft, setDraft] = useState<Filters>(init)
  const [f, setF] = useState<Filters>(init)
  const params = { from: f.from, to: f.to, projectIds: f.projectIds.join(','), client: f.client, taskId: f.taskId, employeeId: f.employeeId, department: f.department, groupBy: f.groupBy }
  const { data, isLoading, error } = useQuery({ queryKey: ['report', params], queryFn: () => api.get<ReportRow[]>('/api/reports/summary', params) })
  const clients = [...new Set((lookups?.projects ?? []).map((p) => p.client).filter((c): c is string => !!c))].sort()
  const projectOptions = (lookups?.projects ?? []).filter((p) => !draft.client || p.client === draft.client)
  // A task can be chosen when exactly one project is picked.
  const project = draft.projectIds.length === 1 ? lookups?.projects.find((p) => p.id === draft.projectIds[0]) : undefined
  const chosen = (lookups?.projects ?? []).filter((p) => f.projectIds.includes(p.id))
  useLiveSearch(draft, () => setF(draft))
  const rows = data ?? []
  const totals = { hours: rows.reduce((s, r) => s + r.workHours, 0), entries: rows.reduce((s, r) => s + r.entries, 0), low: rows.reduce((s, r) => s + r.lowCount, 0) }
  const groups: GroupBy[] = isSupervisor ? ['Employee', 'Project', 'Task', 'Subtask', 'Date', 'Supervisor'] : ['Date', 'Project', 'Task', 'Subtask']
  const isTime = f.groupBy === 'Date'
  const label = (r: ReportRow) => (isTime ? `${r.key.slice(8, 10)}/${r.key.slice(5, 7)}` : r.label.replace(/^\d{6}\s*/, '').slice(0, 26))

  const pdf = () => exportPdf({
    title: `Productivity report by ${f.groupBy.toLowerCase()}`, fileName: `productivity-report-${f.groupBy.toLowerCase()}-${f.from}-to-${f.to}.pdf`,
    subtitle: `${f.from} to ${f.to}${chosen.length ? ' · ' + (chosen.length > 3 ? `${chosen.length} projects` : chosen.map((p) => p.name).join(', ')) : ''}`,
    headers: [f.groupBy, 'Entries', 'Employees', 'Hours', 'Units', 'Unit Type', 'Units / Hour', '% of Target', 'Below Target'],
    rows: rows.map((r) => [r.label, r.entries, r.employees, fmtNum(r.workHours, 1), fmtNum(r.units, 0), r.unitTypes, fmtNum(r.unitsPerHour, 1), r.percentOfTarget == null ? '' : `${Math.round(r.percentOfTarget)}%`, r.lowCount]),
  })

  return (
    <div className="space-y-4">
      <SearchPanel onSubmit={() => setF(draft)}
        buttons={<>
          <button type="button" className="btn-secondary" onClick={() => { setDraft(init); setF(init) }}><RotateCcw className="h-4 w-4" /> Reset</button></>}
        exports={<>
          <button type="button" className="btn-secondary" onClick={() => api.download('/api/reports/summary', params, 'xlsx')}><ExcelIcon /> Excel</button>
          <button type="button" className="btn-secondary" disabled={!rows.length} onClick={pdf}><PdfIcon /> PDF</button>
        </>}>
        <Field label="Date from"><DatePicker value={draft.from} onChange={(v) => setDraft({ ...draft, from: v })} /></Field>
        <Field label="Date to"><DatePicker value={draft.to} onChange={(v) => setDraft({ ...draft, to: v })} /></Field>
        {clients.length > 0 && <Field label="Office / Client"><Combobox allowClear placeholder="All offices" value={draft.client}
          options={clients.map((c) => ({ value: c, label: c }))}
          onChange={(v) => {
            const client = v === '' ? '' : String(v)
            // Choosing an office selects all of its projects in one go.
            const ids = client ? (lookups?.projects ?? []).filter((p) => p.client === client).map((p) => p.id) : []
            setDraft({ ...draft, client, projectIds: ids, taskId: '' })
          }} /></Field>}
        <Field label="Project Name"><MultiSelect placeholder="All projects" noun="projects" value={draft.projectIds}
          options={projectOptions.map((p) => ({ value: p.id, label: p.name }))}
          onChange={(v) => setDraft({ ...draft, projectIds: v as number[], taskId: '' })} /></Field>
        <Field label="Task"><Combobox allowClear disabled={!project} placeholder={project ? '-- Task --' : 'Choose one project'} value={draft.taskId}
          options={(project?.tasks ?? []).map((t) => ({ value: t.id, label: t.name, hint: t.unitType }))} onChange={(v) => setDraft({ ...draft, taskId: v === '' ? '' : Number(v) })} /></Field>
        {isSupervisor && <Field label="Employee"><Combobox allowClear placeholder="All employees" value={draft.employeeId}
          options={(lookups?.employees ?? []).map((e) => ({ value: e.id, label: `${e.code} - ${e.fullName}` }))} onChange={(v) => setDraft({ ...draft, employeeId: v === '' ? '' : Number(v) })} /></Field>}
        <Field label="Group by"><select className="input" value={draft.groupBy} onChange={(e) => setDraft({ ...draft, groupBy: e.target.value as GroupBy })}>{groups.map((g) => <option key={g}>{g}</option>)}</select></Field>
      </SearchPanel>

      {error ? <ErrorState error={error} /> : (
        <>
          <div className="grid grid-cols-1 gap-3 sm:grid-cols-3">
            <StatTile label="Hours of production" value={fmtNum(totals.hours, 0)} />
            <StatTile label="Entries" value={totals.entries.toLocaleString()} tone="steel" />
            <StatTile label="Below-target entries" value={totals.low.toLocaleString()} tone={totals.low ? 'red' : 'green'} />
          </div>

          <ChartDeck id="reports" charts={(['workHours', 'units', 'percentOfTarget'] as const).map((m) => ({
            key: m, label: METRIC[m].name,
            node: <ChartCard key={`${m}-${isTime}`} title={`${METRIC[m].name} by ${f.groupBy.toLowerCase()}`} valueName={METRIC[m].name} height={240}
              types={isTime ? ['bar', 'line', 'area', 'table'] : m === 'percentOfTarget' ? ['hbar', 'bar', 'table'] : ['hbar', 'bar', 'donut', 'pie', 'table']}
              format={METRIC[m].fmt}
              data={rows.filter((r) => r[m] != null).slice(0, isTime ? 120 : 25).map((r) => ({ label: label(r), value: r[m] as number, full: r.label }))} />,
          }))} />

          <Panel title="Productivity Report" subtitle={`${f.from} to ${f.to} · grouped by ${f.groupBy.toLowerCase()}`} pad={false}>
            <PmpTable<ReportRow> loading={isLoading} rows={rows} rowKey={(r) => r.key} cols={[
              { key: 'l', header: f.groupBy, render: (r) => <span className="font-medium text-slate-900 dark:text-white">{r.label}</span> },
              { key: 'e', header: 'Entries', align: 'right', render: (r) => r.entries },
              ...(f.groupBy !== 'Employee' ? [{ key: 'p', header: 'Employees', align: 'right' as const, render: (r: ReportRow) => r.employees }] : []),
              { key: 'h', header: 'Hours', align: 'right', render: (r) => fmtNum(r.workHours, 1) },
              { key: 'u', header: 'Units Completed', align: 'right', render: (r) => fmtNum(r.units, 0) },
              { key: 't', header: 'Unit Type', render: (r) => r.unitTypes.includes(',') ? 'Mixed' : r.unitTypes },
              { key: 'uh', header: 'Units / Hour', align: 'right', render: (r) => fmtNum(r.unitsPerHour, 1) },
              { key: 'pc', header: '% of Target', render: (r) => <PctBar value={r.percentOfTarget} /> },
              { key: 'lo', header: 'Below Target', align: 'right', render: (r) => r.lowCount ? <span className="font-semibold text-accent">{r.lowCount}</span> : 0 },
            ]} />
          </Panel>
        </>
      )}
    </div>
  )
}
