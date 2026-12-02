import { useMemo, useState } from 'react'
import {
  Area, AreaChart, Bar, BarChart, CartesianGrid, Cell, Line, LineChart, Pie, PieChart, ResponsiveContainer, Tooltip, XAxis, YAxis,
} from 'recharts'
import { AreaChart as AreaIcon, BarChart3, BarChartHorizontal, Donut, LineChart as LineIcon, PieChart as PieIcon, Table2 } from 'lucide-react'
import { clsx } from './ui'

/** Validated categorical palette (dataviz validator: all checks pass). Slot 1 is the DDD blue. Fixed order, never cycled. */
export const SERIES = ['#2f7fc0', '#f47230', '#00b894', '#f2a600', '#ee7fac', '#008a17']
const SERIES_DARK = ['#4b97d6', '#e76624', '#00a888', '#d28e05', '#e24d8b', '#0aac23']
const OTHER = '#94a3b8'

export type ChartType = 'bar' | 'hbar' | 'line' | 'area' | 'pie' | 'donut' | 'table'
export type Datum = { label: string; value: number; full?: string }

const ICONS: Record<ChartType, { icon: typeof BarChart3; name: string }> = {
  bar: { icon: BarChart3, name: 'Bar' }, hbar: { icon: BarChartHorizontal, name: 'Horizontal bar' }, line: { icon: LineIcon, name: 'Line' },
  area: { icon: AreaIcon, name: 'Area' }, pie: { icon: PieIcon, name: 'Pie' }, donut: { icon: Donut, name: 'Donut' }, table: { icon: Table2, name: 'Table' },
}

/**
 * One measure, switchable chart type (bar / horizontal bar / line / area / pie / donut / table).
 * Never two y-axes: a second measure gets its own ChartCard.
 */
export function ChartCard({ title, subtitle, data, types = ['bar', 'line', 'area', 'table'], initial, format = (v) => v.toLocaleString(), valueName = 'Value', height = 220 }: {
  title: string; subtitle?: string; data: Datum[]; types?: ChartType[]; initial?: ChartType
  format?: (v: number) => string; valueName?: string; height?: number
}) {
  const [type, setType] = useState<ChartType>(initial ?? types[0])
  const dark = typeof document !== 'undefined' && document.documentElement.classList.contains('dark')
  const pal = dark ? SERIES_DARK : SERIES
  const axis = { fontSize: 11, fill: dark ? '#94a3b8' : '#64748b' }

  // Parts-of-whole: largest first, max 6 named slices + "Other" (no 7th generated hue).
  const slices = useMemo(() => {
    const sorted = [...data].filter((d) => d.value > 0).sort((a, b) => b.value - a.value)
    if (sorted.length <= 6) return sorted
    const rest = sorted.slice(5).reduce((s, d) => s + d.value, 0)
    return [...sorted.slice(0, 5), { label: 'Other', value: rest }]
  }, [data])
  const total = data.reduce((s, d) => s + d.value, 0)

  // eslint-disable-next-line @typescript-eslint/no-explicit-any
  const tip = ({ active, payload }: any) =>
    active && payload?.length ? (
      <div className="rounded-lg border border-slate-200 bg-white px-3 py-2 text-xs shadow-lg dark:border-slate-700 dark:bg-slate-900">
        <p className="mb-0.5 font-semibold text-slate-900 dark:text-white">{payload[0].payload.full ?? payload[0].payload.label}</p>
        <p className="text-slate-600 dark:text-slate-300">{valueName}: <b>{format(payload[0].value)}</b>{type === 'pie' || type === 'donut' ? ` · ${total ? Math.round((payload[0].value / total) * 100) : 0}%` : ''}</p>
      </div>
    ) : null

  const grid = <CartesianGrid strokeDasharray="0" stroke={dark ? '#1e293b' : '#eef2f6'} vertical={false} />
  const body = data.length === 0 ? (
    <div className="flex h-full items-center justify-center text-sm text-slate-400">No data for this period</div>
  ) : type === 'table' ? (
    <div className="h-full overflow-y-auto">
      <table className="data-table">
        <thead className="sticky top-0"><tr><th className="px-3 py-2 text-left">Item</th><th className="px-3 py-2 text-right">{valueName}</th><th className="px-3 py-2 text-right">Share</th></tr></thead>
        <tbody>{data.map((d, i) => (
          <tr key={d.label + i}>
            <td className="px-3 py-1.5">{d.full ?? d.label}</td><td className="px-3 py-1.5 text-right tabular-nums">{format(d.value)}</td>
            <td className="px-3 py-1.5 text-right tabular-nums text-slate-500">{total ? `${((d.value / total) * 100).toFixed(1)}%` : '—'}</td>
          </tr>))}</tbody>
      </table>
    </div>
  ) : (
    <ResponsiveContainer>
      {type === 'pie' || type === 'donut' ? (
        <PieChart>
          <Tooltip content={tip} />
          <Pie data={slices} dataKey="value" nameKey="label" innerRadius={type === 'donut' ? '58%' : 0} outerRadius="85%" paddingAngle={1}
            stroke={dark ? '#0f172a' : '#ffffff'} strokeWidth={2} isAnimationActive>
            {slices.map((s, i) => <Cell key={s.label} fill={s.label === 'Other' ? OTHER : pal[i]} />)}
          </Pie>
        </PieChart>
      ) : type === 'hbar' ? (
        <BarChart data={data} layout="vertical" margin={{ top: 4, right: 16, left: 4, bottom: 4 }}>
          {grid}
          <XAxis type="number" tick={axis} tickLine={false} axisLine={false} tickFormatter={(v) => format(v)} />
          <YAxis type="category" dataKey="label" width={140} tick={axis} tickLine={false} axisLine={false} />
          <Tooltip content={tip} cursor={{ fill: dark ? 'rgba(148,163,184,.08)' : 'rgba(47,127,192,.06)' }} />
          <Bar dataKey="value" fill={pal[0]} radius={[0, 4, 4, 0]} maxBarSize={22} />
        </BarChart>
      ) : type === 'line' ? (
        <LineChart data={data} margin={{ top: 8, right: 12, left: -8, bottom: 0 }}>
          {grid}
          <XAxis dataKey="label" tick={axis} tickLine={false} axisLine={false} minTickGap={20} />
          <YAxis tick={axis} tickLine={false} axisLine={false} tickFormatter={(v) => format(v)} width={56} />
          <Tooltip content={tip} cursor={{ stroke: '#94a3b8', strokeDasharray: '3 3' }} />
          <Line type="monotone" dataKey="value" stroke={pal[0]} strokeWidth={2} dot={{ r: 3, fill: pal[0], strokeWidth: 2, stroke: dark ? '#0f172a' : '#fff' }} activeDot={{ r: 5 }} />
        </LineChart>
      ) : type === 'area' ? (
        <AreaChart data={data} margin={{ top: 8, right: 12, left: -8, bottom: 0 }}>
          <defs><linearGradient id={`g-${title}`} x1="0" y1="0" x2="0" y2="1"><stop offset="0%" stopColor={pal[0]} stopOpacity={0.35} /><stop offset="100%" stopColor={pal[0]} stopOpacity={0.02} /></linearGradient></defs>
          {grid}
          <XAxis dataKey="label" tick={axis} tickLine={false} axisLine={false} minTickGap={20} />
          <YAxis tick={axis} tickLine={false} axisLine={false} tickFormatter={(v) => format(v)} width={56} />
          <Tooltip content={tip} cursor={{ stroke: '#94a3b8', strokeDasharray: '3 3' }} />
          <Area type="monotone" dataKey="value" stroke={pal[0]} strokeWidth={2} fill={`url(#g-${title})`} />
        </AreaChart>
      ) : (
        <BarChart data={data} margin={{ top: 8, right: 12, left: -8, bottom: 0 }}>
          {grid}
          <XAxis dataKey="label" tick={axis} tickLine={false} axisLine={false} minTickGap={8} interval="preserveStartEnd" />
          <YAxis tick={axis} tickLine={false} axisLine={false} tickFormatter={(v) => format(v)} width={56} />
          <Tooltip content={tip} cursor={{ fill: dark ? 'rgba(148,163,184,.08)' : 'rgba(47,127,192,.06)' }} />
          <Bar dataKey="value" fill={pal[0]} radius={[4, 4, 0, 0]} maxBarSize={36} />
        </BarChart>
      )}
    </ResponsiveContainer>
  )

  return (
    <section className="card overflow-hidden">
      <header className="flex flex-wrap items-center gap-2 border-b border-slate-100 px-4 py-2 dark:border-slate-800">
        <div className="min-w-0 flex-1">
          <h3 className="text-sm font-semibold text-slate-900 dark:text-white">{title}</h3>
          {subtitle && <p className="text-xs text-slate-500">{subtitle}</p>}
        </div>
        <div className="inline-flex rounded-lg border border-slate-200 bg-slate-50 p-0.5 dark:border-slate-700 dark:bg-slate-800" role="group" aria-label="Chart type">
          {types.map((t) => {
            const I = ICONS[t]
            return (
              <button key={t} type="button" onClick={() => setType(t)} title={I.name} aria-label={I.name} aria-pressed={type === t}
                className={clsx('rounded-md p-1.5 transition', type === t ? 'bg-white text-brand-600 shadow-sm dark:bg-slate-950 dark:text-white' : 'text-slate-400 hover:text-slate-700 dark:hover:text-slate-200')}>
                <I.icon className="h-4 w-4" />
              </button>
            )
          })}
        </div>
      </header>
      <div className="px-3 py-2" style={{ height }}>{body}</div>
      {(type === 'pie' || type === 'donut') && slices.length > 0 && (
        <ul className="flex flex-wrap gap-x-4 gap-y-1 border-t border-slate-100 px-4 py-2.5 text-xs dark:border-slate-800">
          {slices.map((s, i) => (
            <li key={s.label} className="flex items-center gap-1.5 text-slate-600 dark:text-slate-300">
              <span className="h-2.5 w-2.5 rounded-sm" style={{ background: s.label === 'Other' ? OTHER : pal[i] }} />
              <span className="max-w-[180px] truncate">{s.label}</span>
              <span className="tabular-nums text-slate-400">{total ? Math.round((s.value / total) * 100) : 0}%</span>
            </li>
          ))}
        </ul>
      )}
    </section>
  )
}
