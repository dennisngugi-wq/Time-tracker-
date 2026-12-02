import { useState } from 'react'
import { Link } from 'react-router-dom'
import { useQuery } from '@tanstack/react-query'
import { AlertTriangle, ArrowDownRight, ArrowUpRight, CheckSquare, Clock, Gauge, Users } from 'lucide-react'
import { api, type Dashboard, type Entry, type ReportRow } from '../api/client'
import { ChartCard } from '../components/ChartCard'
import { ChartDeck } from '../components/ChartDeck'
import { Combobox } from '../components/Combobox'
import { Panel, PmpTable, StatTile } from '../components/pmp'
import { useLookups } from '../components/pickers'
import { ErrorState, Loading, PctBar, Segmented, StatusBadge, clsx } from '../components/ui'
import { useAuth } from '../lib/auth'
import { daysAgo, fmtDate, fmtNum, today } from '../lib/format'

const RANGES = [{ value: '7', label: '7 days' }, { value: '30', label: '30 days' }, { value: '90', label: '90 days' }] as const
type Range = (typeof RANGES)[number]['value']
const dmy = (d: string) => `${d.slice(8, 10)}/${d.slice(5, 7)}/${d.slice(0, 4)}`

export default function DashboardPage() {
  const { me, isSupervisor } = useAuth()
  const [range, setRange] = useState<Range>('30')
  const [projectId, setProjectId] = useState<number | ''>('')
  const { data: lookups } = useLookups()
  const { data, isLoading, error } = useQuery({
    queryKey: ['dashboard', range, projectId],
    queryFn: () => api.get<Dashboard>('/api/dashboard', { from: daysAgo(Number(range) - 1), to: today(), projectId }),
  })
  const days = (data?.trend ?? []).filter((t) => t.entries > 0)
  const short = (d: string) => fmtDate(d, { day: '2-digit', month: 'short' })

  return (
    <div className="space-y-4">
      <div className="card flex flex-wrap items-center gap-3 px-5 py-3">
        <div className="min-w-0 basis-full sm:basis-auto sm:flex-1">
          <h2 className="text-lg font-semibold text-slate-900 dark:text-white">Dashboard</h2>
          <p className="text-xs text-slate-500">{isSupervisor ? 'Production overview for your team' : `Your production, ${me?.fullName}`}</p>
        </div>
        <div className="w-full sm:w-72"><Combobox allowClear placeholder="All projects" value={projectId}
          options={(lookups?.projects ?? []).map((p) => ({ value: p.id, label: p.name }))} onChange={(v) => setProjectId(v === '' ? '' : Number(v))} /></div>
        <Segmented value={range} options={[...RANGES]} onChange={setRange} />
      </div>

      {isLoading ? <Loading variant="cards" /> : error ? <ErrorState error={error} /> : data && (
        <>
          <div className="grid grid-cols-2 gap-3 xl:grid-cols-4">
            <StatTile label="Hours of production" value={fmtNum(data.kpis.workHours, 0)} icon={<Clock className="h-5 w-5" />} sub={<Delta now={data.kpis.workHours} prev={data.previousKpis.workHours} />} />
            <StatTile label="Average % of target" value={data.kpis.percentOfTarget == null ? '—' : `${Math.round(data.kpis.percentOfTarget)}%`} icon={<Gauge className="h-5 w-5" />}
              tone={data.kpis.percentOfTarget == null ? 'steel' : data.kpis.percentOfTarget >= 100 ? 'green' : data.kpis.percentOfTarget >= 90 ? 'amber' : 'red'}
              sub={<Delta now={data.kpis.percentOfTarget} prev={data.previousKpis.percentOfTarget} />} />
            <StatTile label={isSupervisor ? 'Employees with entries' : 'Entries logged'} value={isSupervisor ? data.kpis.activeEmployees : data.kpis.entries} icon={<Users className="h-5 w-5" />} tone="steel"
              sub={`${data.kpis.entries.toLocaleString()} entries in ${range} days`} />
            {isSupervisor
              ? <Link to="/productivity-entries/approvals"><StatTile label="Waiting for approval" value={data.kpis.pendingApprovals} icon={<CheckSquare className="h-5 w-5" />} tone={data.kpis.pendingApprovals ? 'amber' : 'green'} sub={data.kpis.pendingApprovals ? 'Review now →' : 'All caught up'} /></Link>
              : <StatTile label="Below-target entries" value={data.kpis.lowProductivity} icon={<AlertTriangle className="h-5 w-5" />} tone={data.kpis.lowProductivity ? 'amber' : 'green'} sub="Under 90% of target" />}
          </div>

          <ChartDeck id="dashboard" charts={[
            { key: 'hours', label: 'Hours per day', node: <ChartCard title="Hours of production per day" subtitle="Productive hours (shift minus breaks)" valueName="Hours"
              data={days.map((t) => ({ label: short(t.date), value: t.workHours, full: fmtDate(t.date, { weekday: 'long', day: 'numeric', month: 'long' }) }))}
              types={['bar', 'area', 'line', 'table']} format={(v) => fmtNum(v, 1)} /> },
            { key: 'target', label: '% of target per day', node: <ChartCard title="Productivity vs target per day" subtitle="Units completed ÷ expected units × 100" valueName="% of target"
              data={days.filter((t) => t.percentOfTarget != null).map((t) => ({ label: short(t.date), value: t.percentOfTarget!, full: fmtDate(t.date, { weekday: 'long', day: 'numeric', month: 'long' }) }))}
              types={['line', 'bar', 'area', 'table']} format={(v) => `${Math.round(v)}%`} /> },
            { key: 'projects', label: 'Hours by project', node: <ChartCard title="Hours by project" valueName="Hours"
              data={data.byProject.map((p) => ({ label: p.label.replace(/^\d{6}\s*/, '').slice(0, 28), value: p.workHours, full: p.label }))}
              types={['donut', 'pie', 'hbar', 'table']} format={(v) => fmtNum(v, 1)} /> },
            { key: 'units', label: 'Units per day', node: <ChartCard title="Units completed per day" valueName="Units"
              data={days.map((t) => ({ label: short(t.date), value: t.units, full: fmtDate(t.date, { weekday: 'long', day: 'numeric', month: 'long' }) }))}
              types={['area', 'bar', 'line', 'table']} format={(v) => fmtNum(v, 0)} /> },
          ]} />

          <Lists data={data} isSupervisor={isSupervisor} />
        </>
      )}
    </div>
  )
}

function Delta({ now, prev }: { now: number | null | undefined; prev: number | null | undefined }) {
  if (now == null || prev == null || prev === 0) return <span>No earlier data to compare</span>
  const d = ((now - prev) / prev) * 100
  return (
    <span className={clsx('inline-flex items-center gap-0.5 font-semibold', d >= 0 ? 'text-emerald-600' : 'text-accent')}>
      {d >= 0 ? <ArrowUpRight className="h-3.5 w-3.5" /> : <ArrowDownRight className="h-3.5 w-3.5" />}{Math.abs(d).toFixed(1)}%
      <span className="font-normal text-slate-400"> vs previous period</span>
    </span>
  )
}

/** One panel, one list at a time: latest entries, top performers or who needs attention. */
function Lists({ data, isSupervisor }: { data: Dashboard; isSupervisor: boolean }) {
  type Tab = 'latest' | 'top' | 'bottom'
  const [tab, setTab] = useState<Tab>('latest')
  const tabs: { value: Tab; label: string }[] = isSupervisor
    ? [{ value: 'latest', label: 'Latest entries' }, { value: 'top', label: 'Top performers' }, { value: 'bottom', label: 'Needs attention' }]
    : [{ value: 'latest', label: 'Latest entries' }]
  return (
    <Panel title={tabs.find((t) => t.value === tab)!.label} subtitle={tab === 'latest' ? undefined : 'People with at least 4 hours on targeted tasks'} pad={false}
      actions={<>
        {tabs.length > 1 && <Segmented value={tab} options={tabs} onChange={setTab} />}
        {tab === 'latest' && <Link to="/productivity-entries" className="text-sm font-semibold text-brand-600 hover:underline dark:text-sky-400">View all</Link>}
      </>}>
      {tab === 'latest' ? (
        <PmpTable<Entry> rows={data.recent} rowKey={(e) => e.id} cols={[
              { key: 'p', header: 'Project Name', render: (e) => <span className="line-clamp-1 max-w-[260px]" title={e.projectName}>{e.projectName}</span> },
              { key: 't', header: 'Task Name', render: (e) => e.taskName },
              { key: 'n', header: 'Employee Name', render: (e) => <span className="font-medium">{e.employeeName}</span> },
              { key: 'c', header: 'Employee ID', render: (e) => e.employeeCode },
              { key: 'u', header: 'Units Completed', align: 'right', render: (e) => `${fmtNum(e.unitsCompleted)} ${e.unitType}` },
              { key: 'pct', header: '% of Target', render: (e) => <PctBar value={e.percentOfTarget} /> },
              { key: 's', header: 'Status', render: (e) => <StatusBadge status={e.status} /> },
              { key: 'd', header: 'Date', render: (e) => dmy(e.workDate) },
            ]} />
      ) : <PeopleTable rows={tab === 'top' ? data.topEmployees : data.bottomEmployees} />}
    </Panel>
  )
}

function PeopleTable({ rows }: { rows: ReportRow[] }) {
  return (
      <PmpTable<ReportRow> rows={rows} rowKey={(r) => r.key} empty="Not enough data yet." cols={[
        { key: 'n', header: 'Employee', render: (r) => <span className="font-medium">{r.label}</span> },
        { key: 'h', header: 'Hours', align: 'right', render: (r) => fmtNum(r.workHours, 1) },
        { key: 'p', header: '% of Target', render: (r) => <PctBar value={r.percentOfTarget} /> },
      ]} />
  )
}
