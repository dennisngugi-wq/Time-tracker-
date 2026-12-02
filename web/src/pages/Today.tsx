import { useEffect, useMemo, useState } from 'react'
import { useQuery } from '@tanstack/react-query'
import { Activity, Clock, Moon, Users } from 'lucide-react'
import { api } from '../api/client'
import type { components } from '../api/schema'
import { ChartCard } from '../components/ChartCard'
import { ChartDeck } from '../components/ChartDeck'
import { fmtClock } from '../components/DayCounter'
import { Pager, Panel, PmpTable, SearchPanel, StatTile, paginate, useLiveSearch } from '../components/pmp'
import { Badge, ErrorState, Field, clsx, type Tone } from '../components/ui'
import { fmtDate, fmtHours } from '../lib/format'

type TodayTeam = components['schemas']['TodayTeamDto']
type Row = components['schemas']['TodayTeamRow'] & { secs: number }
const STATUS_TONE: Record<string, Tone> = { Working: 'green', 'On break': 'blue', Idle: 'amber', Away: 'slate', Logged: 'blue', 'Not started': 'slate', 'Awaiting approval': 'amber' }

/** Live board: each team member's hours today against the 8h day. Counters reset at midnight. */
export default function TodayPage() {
  const { data, isLoading, error, dataUpdatedAt } = useQuery({ queryKey: ['today-team'], queryFn: () => api.get<TodayTeam>('/api/today/team'), refetchInterval: 30_000 })
  const [, tick] = useState(0)
  useEffect(() => { const t = setInterval(() => tick((x) => x + 1), 1000); return () => clearInterval(t) }, [])
  const [draft, setDraft] = useState({ q: '', status: '' })
  const [f, setF] = useState(draft)
  useLiveSearch(draft, () => { setF(draft); setPage(1) }, ['q'])
  const [page, setPage] = useState(1)
  const [size, setSize] = useState(25)

  const all: Row[] = useMemo(() => (data?.rows ?? []).map((r) => ({
    ...r, secs: r.secondsToday + (r.status === 'Working' ? Math.max(0, Math.floor((Date.now() - dataUpdatedAt) / 1000)) : 0),
  })), [data, dataUpdatedAt, Math.floor(Date.now() / 1000)]) // eslint-disable-line react-hooks/exhaustive-deps
  const rows = all.filter((r) => {
    const s = f.q.trim().toLowerCase()
    return (!s || r.fullName.toLowerCase().includes(s) || r.code.toLowerCase().includes(s))
      && (!f.status || (f.status === 'done' ? r.secs >= r.targetSeconds : r.status === f.status))
  })
  const count = (s: string) => all.filter((r) => r.status === s).length
  const buckets = [['Working', count('Working')], ['Idle', count('Idle')], ['Away', count('Away')], ['Logged only', count('Logged')], ['Not started', count('Not started')]] as const

  return (
    <div className="space-y-4">
      <div className="grid grid-cols-2 gap-3 xl:grid-cols-4">
        <StatTile label="Working now" value={count('Working')} tone="green" icon={<Activity className="h-5 w-5" />} sub="Active on their laptop or clocked in" />
        <StatTile label="Idle / away" value={count('Idle') + count('Away')} tone="amber" icon={<Moon className="h-5 w-5" />} sub="No input, screen off, locked or asleep" />
        <StatTile label="Completed 8 hours" value={all.filter((r) => r.secs >= r.targetSeconds).length} tone="navy" icon={<Clock className="h-5 w-5" />} sub="Counters reset at midnight" />
        <StatTile label="Not started" value={count('Not started')} tone="steel" icon={<Users className="h-5 w-5" />} sub={`of ${all.length.toLocaleString()} in your team`} />
      </div>

      <ChartDeck id="today" charts={[
        { key: 'status', label: 'Team status', node: <ChartCard title="Team status now" valueName="People" types={['donut', 'pie', 'bar', 'table']} height={180}
          data={buckets.filter(([, v]) => v > 0).map(([label, value]) => ({ label, value }))} format={(v) => String(v)} /> },
        { key: 'hours', label: 'Hours worked today', node: <ChartCard title="Hours worked today (top 15)" valueName="Hours" types={['hbar', 'bar', 'table']} height={180}
          data={[...all].sort((a, b) => b.secs - a.secs).slice(0, 15).filter((r) => r.secs > 0).map((r) => ({ label: r.fullName.split(' ').slice(0, 2).join(' '), value: +(r.secs / 3600).toFixed(2), full: `${r.fullName} (${r.code})` }))}
          format={(v) => `${v.toFixed(1)} h`} /> },
      ]} />

      <SearchPanel onSubmit={() => { setF(draft); setPage(1) }}
        buttons={<><button type="button" className="btn-secondary" onClick={() => { setDraft({ q: '', status: '' }); setF({ q: '', status: '' }) }}>Reset</button></>}>
        <Field label="Employee Id / Name"><input className="input" value={draft.q} onChange={(e) => setDraft({ ...draft, q: e.target.value })} placeholder="e.g. NBO2041 or a name" /></Field>
        <Field label="Status"><select className="input" value={draft.status} onChange={(e) => setDraft({ ...draft, status: e.target.value })}>
          <option value="">Everyone</option><option>Working</option><option>On break</option><option>Idle</option><option>Away</option><option value="Logged">Logged only</option><option>Not started</option><option>Awaiting approval</option><option value="done">Completed 8h</option>
        </select></Field>
      </SearchPanel>

      <Panel title="Today's Working Time" subtitle={data ? `${fmtDate(data.date, { weekday: 'long', day: 'numeric', month: 'long', year: 'numeric' })} · live, refreshes every 30 seconds` : undefined} pad={false}>
        {error ? <ErrorState error={error} /> : (
          <>
            <Pager page={page} pageSize={size} total={rows.length} onPage={setPage} onPageSize={(n) => { setSize(n); setPage(1) }} />
            <PmpTable<Row> loading={isLoading} rows={paginate(rows, page, size)} rowKey={(r) => r.employeeId} cols={[
              { key: 'n', header: 'Employee Name', render: (r) => <span className="font-medium text-slate-900 dark:text-white">{r.fullName}</span> },
              { key: 'c', header: 'Employee ID', render: (r) => r.code },
              { key: 'd', header: 'Department', render: (r) => r.department ?? '—' },
              { key: 's', header: 'Status', render: (r) => <Badge tone={STATUS_TONE[r.status] ?? 'slate'}>{r.status === 'Working' && <span className="h-1.5 w-1.5 animate-pulse rounded-full bg-emerald-500" />}{r.status}</Badge> },
              { key: 't', header: 'Time Today', render: (r) => <span className="font-mono tabular-nums">{fmtClock(r.secs)}</span> },
              { key: 'p', header: 'Progress to 8h', className: 'min-w-[180px]', render: (r) => {
                const pct = Math.min(100, (r.secs / r.targetSeconds) * 100)
                return <div className="flex items-center gap-2"><div className="h-2 flex-1 overflow-hidden rounded-full bg-slate-200 dark:bg-slate-700"><div className={clsx('h-full rounded-full', pct >= 100 ? 'bg-brand-600' : 'bg-emerald-500')} style={{ width: `${pct}%` }} /></div><span className="w-9 text-right text-xs tabular-nums text-slate-500">{Math.floor(pct)}%</span></div>
              } },
              { key: 'l', header: 'Logged Entries', align: 'right', render: (r) => r.loggedHours ? fmtHours(r.loggedHours) : '—' },
              { key: 'k', header: 'Last Task', render: (r) => <span className="text-slate-500">{r.lastTask ?? '—'}</span> },
            ]} />
            {rows.length > 0 && <Pager page={page} pageSize={size} total={rows.length} onPage={setPage} bottom />}
          </>
        )}
      </Panel>
    </div>
  )
}
