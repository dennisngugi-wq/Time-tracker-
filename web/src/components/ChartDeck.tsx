import { useState, type ReactNode } from 'react'
import { BarChart3, ChevronDown } from 'lucide-react'
import { clsx } from './ui'

export type DeckChart = { key: string; label: string; node: ReactNode }

/**
 * Shows only two charts at a time (on phones, the one picked last) so pages stay short; the rest are one tap away.
 * Pick charts from the row of names; picking a third replaces the older one. "Hide charts" folds them away.
 * Each page remembers its choice in this browser.
 */
export function ChartDeck({ id, charts, initial, max = 2 }: { id: string; charts: DeckChart[]; initial?: string[]; max?: number }) {
  const storeKey = `prs-charts:${id}`
  const read = (): { keys: string[]; hidden: boolean } => {
    try {
      const v = JSON.parse(localStorage.getItem(storeKey) ?? 'null')
      if (v && Array.isArray(v.keys)) return v
    } catch { /* first visit or private mode */ }
    return { keys: initial ?? charts.slice(0, max).map((c) => c.key), hidden: false }
  }
  const [state, setState] = useState(read)
  const save = (next: { keys: string[]; hidden: boolean }) => {
    setState(next)
    try { localStorage.setItem(storeKey, JSON.stringify(next)) } catch { /* ignore */ }
  }
  const keys = state.keys.filter((k) => charts.some((c) => c.key === k))
  const shown = (keys.length ? keys : charts.slice(0, max).map((c) => c.key)).slice(0, max)
  const pick = (k: string) => {
    if (shown.includes(k)) { if (shown.length > 1) save({ ...state, keys: shown.filter((x) => x !== k) }); return }
    save({ hidden: false, keys: [...shown, k].slice(-max) })
  }

  return (
    <section className="space-y-3" aria-label="Charts">
      <div className="flex items-center gap-2">
        <BarChart3 className="h-4 w-4 shrink-0 text-slate-400" />
        <div className="no-scrollbar flex flex-1 gap-1.5 overflow-x-auto" role="group" aria-label="Choose charts">
          {charts.map((c) => {
            const on = !state.hidden && shown.includes(c.key)
            return (
              <button key={c.key} type="button" onClick={() => pick(c.key)} aria-pressed={on}
                className={clsx('whitespace-nowrap rounded-full border px-3 py-1 text-[12.5px] font-medium transition',
                  on ? 'border-brand-600 bg-brand-600 text-white' : 'border-slate-300 bg-white text-slate-600 hover:border-brand-500 hover:text-brand-700 dark:border-slate-700 dark:bg-slate-900 dark:text-slate-300')}>
                {c.label}
              </button>
            )
          })}
        </div>
        <button type="button" onClick={() => save({ ...state, hidden: !state.hidden })} aria-expanded={!state.hidden}
          className="inline-flex shrink-0 items-center gap-1 rounded-lg px-2 py-1 text-[12.5px] font-medium text-slate-500 hover:bg-slate-100 hover:text-slate-800 dark:hover:bg-slate-800 dark:hover:text-white">
          {state.hidden ? 'Show charts' : 'Hide charts'}<ChevronDown className={clsx('h-4 w-4 transition', !state.hidden && 'rotate-180')} />
        </button>
      </div>
      {!state.hidden && (
        <div className={clsx('grid gap-4', shown.length > 1 && 'lg:grid-cols-2')}>
          {shown.map((k, i) => <div key={k} className={clsx(i < shown.length - 1 && 'max-lg:hidden')}>{charts.find((c) => c.key === k)!.node}</div>)}
        </div>
      )}
    </section>
  )
}
