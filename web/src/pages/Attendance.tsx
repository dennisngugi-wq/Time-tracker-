import { useState } from 'react'
import { useNavigate, useSearchParams } from 'react-router-dom'
import { useQuery } from '@tanstack/react-query'
import { AlertTriangle, Clock, Laptop, PenLine } from 'lucide-react'
import { api } from '../api/client'
import { DatePicker } from '../components/DatePicker'
import { Pager, Panel, PmpTable, SearchPanel, StatTile, paginate, useLiveSearch } from '../components/pmp'
import { Badge, ErrorState, Field, clsx } from '../components/ui'
import { useAuth } from '../lib/auth'
import { exportPdf } from '../lib/pdf'
import { daysAgo, fmtDate, today } from '../lib/format'
import { PdfIcon, ExcelIcon, CsvIcon } from '../components/FileIcons'

type Row = {
  employeeId: number; code: string; fullName: string; date: string; firstActivityUtc: string | null; lastActivityUtc: string | null
  activeSeconds: number; idleSeconds: number; awaySeconds: number; segments: number; topApp: string | null; prsWorkMinutes: number; breakSeconds?: number
}

/** Difference that needs a look: PRS says 30+ minutes more than the computer recorded. */
const OVER = 30 * 60

export const hms = (s: number) => `${Math.floor(s / 3600)}:${String(Math.floor((s % 3600) / 60)).padStart(2, '0')}`
export const clockTime = (iso?: string | null) => (iso ? new Date(iso).toLocaleTimeString('en-GB', { hour: '2-digit', minute: '2-digit' }) : '—')

/** Recorded by the desktop app vs written in the PRS, per person per day. Click a row for the full day. */
export default function AttendancePage() {
  const nav = useNavigate()
  const { can } = useAuth()
  const team = can('CreateForOthers') || can('ViewTeamToday')
  // Deep-linked from an entry's "export this week's log" link - ?from=&to=&q=
  const [sp] = useSearchParams()
  const blank = { from: sp.get('from') || daysAgo(6), to: sp.get('to') || today(), q: sp.get('q') || '', only: '' }
  const [draft, setDraft] = useState(blank)
  const [f, setF] = useState(blank)
  const [page, setPage] = useState(1)
  useLiveSearch(draft, () => { setF(draft); setPage(1) }, ['q'])
  const [size, setSize] = useState(25)
  const params = { from: f.from, to: f.to, q: f.q || undefined }
  const { data, isLoading, error } = useQuery({ queryKey: ['attendance', params], queryFn: () => api.get<Row[]>('/api/shifts', params) })

  const diff = (r: Row) => r.prsWorkMinutes * 60 - r.activeSeconds
  const all = data ?? []
  const rows = all.filter((r) => !f.only || (f.only === 'over' ? diff(r) > OVER : f.only === 'noprs' ? r.prsWorkMinutes === 0 : r.activeSeconds === 0))
  const recorded = all.reduce((a, r) => a + r.activeSeconds, 0)
  const prs = all.reduce((a, r) => a + r.prsWorkMinutes * 60, 0)

  return (
    <div className="space-y-4">
      <div className="grid grid-cols-2 gap-3 xl:grid-cols-4">
        <StatTile label="Recorded" value={hms(recorded)} tone="navy" icon={<Laptop className="h-5 w-5" />} sub="Active on the computer" />
        <StatTile label="PRS filled" value={hms(prs)} tone="steel" icon={<PenLine className="h-5 w-5" />} sub="Work hours in entries" />
        <StatTile label="PRS above recorded" value={all.filter((r) => diff(r) > OVER).length} tone="red" icon={<AlertTriangle className="h-5 w-5" />} sub="Days, by 30+ minutes" />
        <StatTile label="No PRS yet" value={all.filter((r) => r.prsWorkMinutes === 0 && r.activeSeconds > 0).length} tone="amber" icon={<Clock className="h-5 w-5" />} sub="Days with recorded time" />
      </div>

      <SearchPanel onSubmit={() => { setF(draft); setPage(1) }}
        buttons={<><button type="button" className="btn-secondary" onClick={() => { setDraft(blank); setF(blank) }}>Reset</button></>}
        exports={<>
          <button type="button" className="btn-secondary" onClick={() => api.download('/api/shifts', params, 'xlsx')}><ExcelIcon /> Excel</button>
          <button type="button" className="btn-secondary" onClick={() => api.download('/api/shifts', params, 'csv')}><CsvIcon /> CSV</button>
          <button type="button" className="btn-secondary" disabled={!rows.length} onClick={() => exportPdf({
            title: 'Attendance', subtitle: `${fmtDate(f.from)} – ${fmtDate(f.to)}`, fileName: `attendance-${f.from}-${f.to}.pdf`, landscape: true,
            headers: ['Date', 'Employee ID', 'Employee Name', 'In', 'Out', 'Recorded', 'Breaks', 'PRS', 'Difference', 'Idle', 'Main app'],
            rows: rows.map((r) => [fmtDate(r.date), r.code, r.fullName, clockTime(r.firstActivityUtc), clockTime(r.lastActivityUtc), hms(r.activeSeconds),
              r.breakSeconds ? hms(r.breakSeconds) : '—', r.prsWorkMinutes ? hms(r.prsWorkMinutes * 60) : '—',
              r.prsWorkMinutes ? `${diff(r) > 0 ? '+' : diff(r) < 0 ? '−' : ''}${hms(Math.abs(diff(r)))}` : 'No PRS', hms(r.idleSeconds), r.topApp ?? '—']) })}>
            <PdfIcon /> PDF</button>
        </>}>
        <Field label="From"><DatePicker value={draft.from} max={today()} onChange={(v) => setDraft({ ...draft, from: v })} /></Field>
        <Field label="To"><DatePicker value={draft.to} max={today()} onChange={(v) => setDraft({ ...draft, to: v })} /></Field>
        {team && <Field label="Employee Id / Name"><input className="input" value={draft.q} onChange={(e) => setDraft({ ...draft, q: e.target.value })} placeholder="e.g. NBO2041 or a name" /></Field>}
        <Field label="Show"><select className="input" value={draft.only} onChange={(e) => setDraft({ ...draft, only: e.target.value })}>
          <option value="">All days</option><option value="over">PRS above recorded</option><option value="noprs">No PRS filled</option><option value="norec">Nothing recorded</option>
        </select></Field>
      </SearchPanel>

      <Panel title="Attendance" subtitle="Recorded by the desktop app vs PRS filled · click a row for the day's activity" pad={false}>
        {error ? <ErrorState error={error} /> : (
          <>
            <Pager page={page} pageSize={size} total={rows.length} onPage={setPage} onPageSize={(n) => { setSize(n); setPage(1) }} />
            <PmpTable<Row> loading={isLoading} rows={paginate(rows, page, size)} rowKey={(r) => `${r.employeeId}-${r.date}`}
              onRowClick={(r) => nav(`/productivity/activity/${r.employeeId}/${r.date}`)}
              cols={[
                { key: 'd', header: 'Date', render: (r) => fmtDate(r.date, { weekday: 'short', day: '2-digit', month: 'short' }) },
                ...(team ? [
                  { key: 'n', header: 'Employee Name', render: (r: Row) => <span className="font-medium text-slate-900 dark:text-white">{r.fullName}</span> },
                  { key: 'c', header: 'Employee ID', render: (r: Row) => r.code },
                ] : []),
                { key: 'i', header: 'In', render: (r) => clockTime(r.firstActivityUtc) },
                { key: 'o', header: 'Out', render: (r) => clockTime(r.lastActivityUtc) },
                { key: 'r', header: 'Recorded', align: 'right', render: (r) => <span className="font-mono tabular-nums">{hms(r.activeSeconds)}</span> },
                { key: 'p', header: 'PRS', align: 'right', render: (r) => <span className="font-mono tabular-nums">{r.prsWorkMinutes ? hms(r.prsWorkMinutes * 60) : '—'}</span> },
                { key: 'x', header: 'Difference', align: 'right', render: (r) => {
                  if (!r.prsWorkMinutes) return <Badge tone="amber">No PRS</Badge>
                  const d = diff(r)
                  return <span className={clsx('font-mono tabular-nums', d > OVER ? 'font-semibold text-accent' : 'text-slate-500')}>{d > 0 ? '+' : d < 0 ? '−' : ''}{hms(Math.abs(d))}</span>
                } },
                { key: 'b', header: 'Breaks', align: 'right', render: (r) => <span className="font-mono tabular-nums text-slate-500">{r.breakSeconds ? hms(r.breakSeconds) : '—'}</span> },
                { key: 'l', header: 'Idle', align: 'right', render: (r) => <span className="font-mono tabular-nums text-slate-500">{hms(r.idleSeconds)}</span> },
                { key: 'a', header: 'Main app', render: (r) => <span className="text-slate-500">{r.topApp ?? '—'}</span> },
              ]} />
            {rows.length > 0 && <Pager page={page} pageSize={size} total={rows.length} onPage={setPage} bottom />}
          </>
        )}
      </Panel>
    </div>
  )
}
