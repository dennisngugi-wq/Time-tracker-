import { useState } from 'react'
import { Link, useNavigate, useParams } from 'react-router-dom'
import { useQuery } from '@tanstack/react-query'
import { ArrowLeft, ChevronLeft, ChevronRight, Keyboard, Laptop, LogIn, LogOut, PenLine, Power } from 'lucide-react'
import { api } from '../api/client'
import type { components } from '../api/schema'
import { ChartCard } from '../components/ChartCard'
import { ChartDeck } from '../components/ChartDeck'
import { DatePicker } from '../components/DatePicker'
import { Panel, PmpTable, StatTile } from '../components/pmp'
import { Badge, ErrorState, Loading, StatusBadge, clsx, type Tone } from '../components/ui'
import { PdfIcon } from '../components/FileIcons'
import { useAuth } from '../lib/auth'
import { fmtDate, isoDate, today } from '../lib/format'
import { exportPdf } from '../lib/pdf'
import { clockTime, hms } from './Attendance'

type Day = components['schemas']['DayAnalysisDto']
type Usage = components['schemas']['UsageRow']
type Gap = components['schemas']['DayGap']
type Seg = components['schemas']['ShiftSegmentDto']

const CAT_TONE: Record<string, Tone> = {
  Work: 'green', Browsing: 'blue', Chat: 'blue', News: 'slate', Other: 'slate',
  Video: 'red', Music: 'red', Social: 'red', Games: 'red', Shopping: 'amber', Betting: 'red',
}
const NON_WORK = new Set(['Video', 'Music', 'Social', 'Games', 'Shopping', 'Betting'])
const BREAK_LABEL: Record<string, string> = { open: 'On break now', pending: 'Not answered yet', break: 'Break', auto: 'Break (no answer)', worked: 'Was working' }
const BREAK_TONE: Record<string, Tone> = { open: 'amber', pending: 'amber', break: 'blue', auto: 'slate', worked: 'green' }
const EVENT_LABEL: Record<string, string> = {
  power_on: 'Computer on', power_off: 'Computer off', started: 'App started', locked: 'Locked', unlocked: 'Unlocked',
  sleep: 'Asleep', wake: 'Woke up', idle: 'Idle (no keyboard/mouse)', back: 'Back',
}
const shift = (d: string, n: number) => { const [y, m, day] = d.split('-').map(Number); return isoDate(new Date(y, m - 1, day + n)) }
const hhmm = (iso: string) => new Date(iso).toLocaleTimeString('en-GB', { hour: '2-digit', minute: '2-digit' })
const pct = (part: number, whole: number) => (whole > 0 ? Math.round((part / whole) * 100) : 0)

/** One person's day: in/out, recorded vs PRS, apps and websites, keyboard/mouse use, idle and off periods. */
export default function ActivityDayPage() {
  const { employeeId = '', date = today() } = useParams()
  const nav = useNavigate()
  const { me, can } = useAuth()
  const { data, isLoading, error } = useQuery({ queryKey: ['activity', employeeId, date], queryFn: () => api.get<Day>(`/api/activity/${employeeId}/${date}`) })
  const [showAll, setShowAll] = useState(false)
  const go = (d: string) => nav(`/productivity/activity/${employeeId}/${d}`)
  const mine = me?.id === Number(employeeId)
  // Apps, sites and the full computer timeline are detailed logs: for the person themself, or for an admin reviewing someone else - not a supervisor just approving hours.
  const detailed = mine || me?.role === 'Admin'
  const canFill = mine ? can('CreateProductivity') && !!me?.allowSelfEntry : can('CreateForOthers')
  const fillLink = (from?: string, to?: string) =>
    `/productivity-entries/create?${new URLSearchParams({ date, ...(mine ? {} : { employeeId }), ...(from ? { start: hhmm(from) } : {}), ...(to ? { end: hhmm(to) } : {}) })}`
  const pdf = () => data && exportPdf({
    title: `${data.fullName} (${data.code}) - computer log`, subtitle: fmtDate(data.date, { weekday: 'long', day: 'numeric', month: 'long', year: 'numeric' }),
    fileName: `activity-log-${data.code}-${data.date}.pdf`,
    headers: ['Time', 'State', 'App / site', 'Window', 'Keyboard / mouse'],
    rows: data.segments.map((s) => [
      `${hhmm(s.startUtc)}-${hhmm(s.endUtc)}`, s.state === 'active' ? 'Active' : 'Idle', s.site ?? s.process ?? '—', s.title ?? '',
      s.state === 'active' ? `${pct(s.inputSeconds, (new Date(s.endUtc).getTime() - new Date(s.startUtc).getTime()) / 1000)}%` : '—',
    ]),
  })

  if (isLoading) return <div className="card"><Loading rows={8} /></div>
  if (error || !data) return <ErrorState error={error} />

  const prsSec = data.prsWorkMinutes * 60
  const worked = data.workedSeconds ?? data.activeSeconds
  const breakSec = (data.breaks ?? []).filter((b) => b.status !== 'worked').reduce((a, b) => a + b.seconds, 0)
  const diff = prsSec - worked
  const nonWork = data.categories.filter((c) => NON_WORK.has(c.name)).reduce((a, c) => a + c.seconds, 0)

  return (
    <div className="space-y-4">
      <div className="card flex flex-wrap items-center gap-3 px-5 py-3">
        <Link to="/productivity/attendance" className="btn-ghost text-sm"><ArrowLeft className="h-4 w-4" /> Attendance</Link>
        <div className="min-w-0 flex-1">
          <h2 className="truncate text-lg font-semibold text-slate-900 dark:text-white">{data.fullName} <span className="font-normal text-slate-500">· {data.code}</span></h2>
          <p className="text-xs text-slate-500">{fmtDate(data.date, { weekday: 'long', day: 'numeric', month: 'long', year: 'numeric' })}</p>
        </div>
        <button className="btn-secondary p-2" onClick={() => go(shift(date, -1))} aria-label="Previous day"><ChevronLeft className="h-4 w-4" /></button>
        <DatePicker className="w-40" value={date} max={today()} onChange={(v) => v && go(v)} />
        <button className="btn-secondary p-2" onClick={() => go(shift(date, 1))} disabled={date >= today()} aria-label="Next day"><ChevronRight className="h-4 w-4" /></button>
        {detailed && <button type="button" className="btn-secondary" disabled={!data.segments.length} onClick={pdf}><PdfIcon /> PDF</button>}
      </div>

      <div className="grid grid-cols-2 gap-3 xl:grid-cols-5">
        <StatTile label="In" value={clockTime(data.firstOnUtc)} tone="steel" icon={<LogIn className="h-5 w-5" />} sub="First activity" />
        <StatTile label="Out" value={clockTime(data.lastOffUtc)} tone="steel" icon={<LogOut className="h-5 w-5" />} sub="Last activity" />
        <StatTile label="Recorded" value={hms(worked)} tone="navy" icon={<Laptop className="h-5 w-5" />} sub={`Breaks ${hms(breakSec)} · idle ${hms(data.idleSeconds)}`} />
        <StatTile label="PRS filled" value={data.prsWorkMinutes ? hms(prsSec) : '—'} tone={diff > 1800 ? 'red' : 'green'} icon={<PenLine className="h-5 w-5" />}
          sub={data.prsWorkMinutes ? `${diff > 0 ? '+' : diff < 0 ? '−' : ''}${hms(Math.abs(diff))} vs recorded` : 'Not filled'} />
        <StatTile label="Keyboard / mouse" value={`${pct(data.inputSeconds, data.activeSeconds)}%`} tone="amber" icon={<Keyboard className="h-5 w-5" />}
          sub={`of recorded time · non-work ${hms(nonWork)}`} />
      </div>

      <ChartDeck id="activity-day" charts={[
        { key: 'minutes', label: 'Active minutes per hour', node: <ChartCard title="Active minutes per hour" valueName="Minutes" types={['bar', 'area', 'table']} height={240}
          data={data.hours.filter((h) => h.activeSeconds + h.idleSeconds > 0).map((h) => ({ label: `${String(h.hour).padStart(2, '0')}:00`, value: Math.round(h.activeSeconds / 60) }))}
          format={(v) => `${v} min`} /> },
        { key: 'category', label: 'Time by category', node: <ChartCard title="Time by category" valueName="Hours" types={['donut', 'hbar', 'table']} height={240}
          data={data.categories.map((c) => ({ label: c.name, value: +(c.seconds / 3600).toFixed(2) }))} format={(v) => `${v.toFixed(2)} h`} /> },
      ]} />

      {detailed && (
        <div className="grid gap-4 lg:grid-cols-2">
          <Panel title="Websites" subtitle="From browser window titles" pad={false}>
            <UsageTable rows={data.sites} empty="No browser use recorded." />
          </Panel>
          <Panel title="Apps" pad={false}>
            <UsageTable rows={data.apps} empty="No app use recorded." />
          </Panel>
        </div>
      )}

      <div className="grid gap-4 lg:grid-cols-2">
        <Panel title="Breaks, idle and computer off" subtitle="Between the first and last activity" pad={false}>
          <PmpTable<Gap> rows={data.gaps} rowKey={(g) => g.startUtc + g.kind} empty="No gaps." cols={[
            { key: 't', header: 'Time', render: (g) => <span className="font-mono tabular-nums">{hhmm(g.startUtc)}–{hhmm(g.endUtc)}</span> },
            { key: 'l', header: 'Length', align: 'right', render: (g) => <span className="font-mono tabular-nums">{hms((new Date(g.endUtc).getTime() - new Date(g.startUtc).getTime()) / 1000)}</span> },
            { key: 'k', header: 'What', render: (g) => <span className="flex items-center gap-2">
              <Badge tone={g.kind === 'off' ? 'red' : g.kind === 'idle' ? 'amber' : 'slate'}>{g.kind === 'off' ? <><Power className="h-3 w-3" /> Off</> : g.kind === 'idle' ? 'Idle' : 'Away'}</Badge>
              <span className="text-xs text-slate-500">{g.detail}</span></span> },
            ...(canFill ? [{ key: 'f', header: '', render: (g: Gap) => <Link className="text-xs text-brand-600 hover:underline" to={fillLink(g.startUtc, g.endUtc)}>Fill PRS</Link> }] : []),
          ]} />
        </Panel>
        <Panel title="PRS entries" actions={canFill ? <Link className="btn-primary py-1 text-xs" to={fillLink(data.firstOnUtc ?? undefined, data.lastOffUtc ?? undefined)}>Fill PRS</Link> : undefined} pad={false}>
          <PmpTable rows={data.entries} rowKey={(e) => e.id} empty="No PRS filled for this day." cols={[
            { key: 't', header: 'Time', render: (e) => <span className="font-mono tabular-nums">{e.start.slice(0, 5)}–{e.end.slice(0, 5)}</span> },
            { key: 'p', header: 'Project / Task', render: (e) => <span><span className="font-medium">{e.project}</span><span className="block text-xs text-slate-500">{e.task} · {e.subtask}</span></span> },
            { key: 'w', header: 'Work', align: 'right', render: (e) => <span className="font-mono tabular-nums">{hms(e.workMinutes * 60)}</span> },
            { key: 's', header: 'Status', render: (e) => <StatusBadge status={e.status} /> },
            { key: 'v', header: 'Made in', render: (e) => e.via ? <Badge tone={e.via === 'desktop app' ? 'blue' : 'slate'}>{e.via === 'desktop app' ? 'App' : 'Website'}</Badge> : '—' },
          ]} />
        </Panel>
      </div>

      <Panel title="Breaks" pad={false}>
        <PmpTable rows={data.breaks ?? []} rowKey={(b) => b.id} empty="No breaks." cols={[
          { key: 't', header: 'Time', render: (b) => <span className="font-mono tabular-nums">{hhmm(b.startUtc)}–{b.endUtc ? hhmm(b.endUtc) : 'now'}</span> },
          { key: 'd', header: 'Length', align: 'right', render: (b) => <span className="font-mono tabular-nums">{hms(b.seconds)}</span> },
          { key: 'r', header: 'Reason', render: (b) => b.reason ?? '—' },
          { key: 's', header: 'Answer', render: (b) => <Badge tone={BREAK_TONE[b.status] ?? 'slate'}>{BREAK_LABEL[b.status] ?? b.status}</Badge> },
          { key: 'f', header: 'From', render: (b) => <span className="text-slate-500">{b.source === 'detected' ? 'Noticed by app' : b.source === 'app' ? 'Paused in app' : 'Paused on website'}</span> },
        ]} />
      </Panel>

      {detailed && (
        <>
          <Panel title="Computer timeline" pad={false}>
            <PmpTable rows={data.events} rowKey={(e) => e.atUtc + e.kind} empty="No events yet (newer app versions send them)." cols={[
              { key: 't', header: 'Time', render: (e) => <span className="font-mono tabular-nums">{hhmm(e.atUtc)}</span> },
              { key: 'k', header: 'Event', render: (e) => <span className={clsx(e.kind === 'power_off' && 'font-semibold text-accent')}>{EVENT_LABEL[e.kind] ?? e.kind}</span> },
              { key: 'd', header: 'Detail', render: (e) => <span className="text-slate-500">{e.detail ?? ''}</span> },
            ]} />
          </Panel>

          <Panel title="All activity" actions={<button className="btn-ghost py-1 text-xs" onClick={() => setShowAll((x) => !x)}>{showAll ? 'Hide' : `Show ${data.segments.length}`}</button>} pad={false}>
            {showAll && <PmpTable<Seg> rows={data.segments} rowKey={(s) => s.startUtc + s.state} cols={[
              { key: 't', header: 'Time', render: (s) => <span className="font-mono tabular-nums">{hhmm(s.startUtc)}–{hhmm(s.endUtc)}</span> },
              { key: 's', header: 'State', render: (s) => <Badge tone={s.state === 'active' ? 'green' : 'amber'}>{s.state === 'active' ? 'Active' : 'Idle'}</Badge> },
              { key: 'a', header: 'App / site', render: (s) => s.site ?? s.process ?? '—' },
              { key: 'w', header: 'Window', className: 'max-w-[420px]', render: (s) => <span className="line-clamp-1 text-slate-500" title={s.title ?? ''}>{s.title ?? ''}</span> },
              { key: 'i', header: 'Keyboard / mouse', align: 'right', render: (s) => s.state === 'active' ? `${pct(s.inputSeconds, (new Date(s.endUtc).getTime() - new Date(s.startUtc).getTime()) / 1000)}%` : '—' },
            ]} />}
          </Panel>
        </>
      )}
    </div>
  )
}

function UsageTable({ rows, empty }: { rows: Usage[]; empty: string }) {
  const total = rows.reduce((a, r) => a + r.seconds, 0)
  return (
    <PmpTable<Usage> rows={rows.slice(0, 15)} rowKey={(r) => r.name} empty={empty} cols={[
      { key: 'n', header: 'Name', render: (r) => <span className="font-medium text-slate-900 dark:text-white">{r.name}</span> },
      { key: 'c', header: 'Category', render: (r) => <Badge tone={CAT_TONE[r.category] ?? 'slate'}>{r.category}</Badge> },
      { key: 't', header: 'Time', align: 'right', render: (r) => <span className="font-mono tabular-nums">{hms(r.seconds)}</span> },
      { key: 'p', header: 'Share', align: 'right', render: (r) => <span className="tabular-nums text-slate-500">{pct(r.seconds, total)}%</span> },
      { key: 'i', header: 'Keyboard / mouse', align: 'right', render: (r) => <span className="tabular-nums text-slate-500">{pct(r.inputSeconds, r.seconds)}%</span> },
    ]} />
  )
}
