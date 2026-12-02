import { Children, isValidElement, useEffect, useLayoutEffect, useRef, useState, type ReactNode } from 'react'
import { ArrowDown, ArrowUp, ChevronDown, SlidersHorizontal } from 'lucide-react'
import { useIsFetching } from '@tanstack/react-query'
import { useLocation } from 'react-router-dom'
import { Empty, Loading, Spinner, clsx } from './ui'

/** Page section: clean card with a title bar and optional actions. Used by every page. */
export function Panel({ title, subtitle, actions, children, className, pad = true }: {
  title: ReactNode; subtitle?: ReactNode; actions?: ReactNode; children: ReactNode; className?: string; pad?: boolean
}) {
  return (
    <section className={clsx('card overflow-clip', className)}>
      <header className="flex flex-col gap-3 border-b sm:flex-row sm:flex-wrap sm:items-center sm:gap-x-4 border-slate-200 bg-gradient-to-r from-brand-50 to-white px-4 py-3 sm:px-5 dark:border-slate-800 dark:from-slate-800/60 dark:to-slate-900">
        <div className="min-w-0 flex-1 border-l-[3px] border-accent pl-3">
          <h2 className="text-base font-semibold tracking-tight text-brand-700 dark:text-white">{title}</h2>
          {subtitle && <p className="mt-0.5 text-[13px] text-slate-500">{subtitle}</p>}
        </div>
        {actions && <div className="no-scrollbar -mx-1 flex items-center gap-2 overflow-x-auto px-1 sm:mx-0 sm:flex-wrap sm:overflow-visible sm:px-0 max-sm:[&_.btn]:shrink-0 max-sm:[&_.btn]:px-3 max-sm:[&_.btn]:py-2 max-sm:[&_.btn]:text-[13px]">{actions}</div>}
      </header>
      <div className={pad ? 'p-5' : ''}>{children}</div>
    </section>
  )
}

export type Col<T> = {
  key: string; header: string; render: (row: T) => ReactNode; align?: 'left' | 'right' | 'center'
  sortable?: boolean; className?: string
  /** On phones: 'title' = the card's heading, 'sub' = small line above it, 'hide' = not shown. Default: first column is the title. */
  card?: 'title' | 'sub' | 'hide'
}

/** Nothing worth showing on a phone card ("—", empty, null). */
const blank = (n: ReactNode): boolean =>
  n == null || n === false || n === '' || n === '—' ||
  (isValidElement<{ children?: ReactNode }>(n) && (n.props.children === '—' || n.props.children == null) && n.type === 'span')

/** Data grid: quiet header row, hover highlight, optional sorting & row click; cards on phones. */
export function PmpTable<T>({ cols, rows, rowKey, loading, empty = 'No results found.', emptyAction, onRowClick, sort, onSort, rowClassName }: {
  cols: Col<T>[]; rows: T[]; rowKey: (r: T) => string | number; loading?: boolean; empty?: string; emptyAction?: ReactNode
  onRowClick?: (r: T) => void; sort?: string; onSort?: (s: string) => void; rowClassName?: (r: T) => string | undefined
}) {
  const title = cols.find((c) => c.card === 'title') ?? cols.find((c) => !c.card) ?? cols[0]
  const subs = cols.filter((c) => c.card === 'sub')
  const rest = cols.filter((c) => c !== title && !c.card)
  return (
    <>
    {/* phones: each row is a compact card - heading, then the filled-in fields two per line, actions at the bottom */}
    <ul className="divide-y divide-slate-200 md:hidden dark:divide-slate-800">
      {loading && <li><Loading rows={4} /></li>}
      {!loading && rows.length === 0 && <li><Empty title={empty} action={emptyAction} /></li>}
      {!loading && rows.map((r) => {
        const fields = rest.filter((c) => c.header).map((c) => [c, c.render(r)] as const).filter(([, v]) => !blank(v))
        const actions = rest.filter((c) => !c.header)
        return (
          <li key={rowKey(r)} onClick={onRowClick ? () => onRowClick(r) : undefined} className={clsx('px-4 py-3', onRowClick && 'active:bg-brand-50', rowClassName?.(r))}>
            {subs.map((c) => <div key={c.key} className="text-xs tabular-nums text-slate-500">{c.render(r)}</div>)}
            <div className="font-semibold text-slate-900 dark:text-white">{title.render(r)}</div>
            {fields.length > 0 && (
              <dl className="mt-2 grid grid-cols-2 gap-x-4 gap-y-2 text-[13px]">
                {fields.map(([c, v]) => (
                  <div key={c.key} className="min-w-0"><dt className="text-[11px] font-medium uppercase tracking-wide text-slate-400">{c.header}</dt><dd className="truncate text-slate-700 dark:text-slate-300">{v}</dd></div>
                ))}
              </dl>
            )}
            {actions.map((c) => <div key={c.key} className="mt-2 flex justify-end" onClick={(e) => e.stopPropagation()}>{c.render(r)}</div>)}
          </li>
        )
      })}
    </ul>
    <div className="table-frame hidden md:block">
      <table className="data-table">
        <thead>
          <tr>
            {cols.map((c) => {
              const active = sort?.replace('-', '') === c.key
              const can = c.sortable && onSort
              return (
                <th key={c.key} onClick={can ? () => onSort!(active && sort!.startsWith('-') ? c.key : `-${c.key}`) : undefined}
                  data-sortable={can ? '' : undefined} aria-sort={active ? (sort!.startsWith('-') ? 'descending' : 'ascending') : undefined}
                  className={clsx('whitespace-nowrap', c.align === 'right' ? '!text-right' : c.align === 'center' ? '!text-center' : '')}>
                  <span className="inline-flex items-center gap-1">{c.header}{active && (sort!.startsWith('-') ? <ArrowDown className="h-3 w-3" /> : <ArrowUp className="h-3 w-3" />)}</span>
                </th>
              )
            })}
          </tr>
        </thead>
        <tbody>
          {loading && <tr><td colSpan={cols.length} className="p-0"><Loading rows={6} /></td></tr>}
          {!loading && rows.length === 0 && <tr><td colSpan={cols.length} className="p-0"><Empty title={empty} action={emptyAction} /></td></tr>}
          {!loading && rows.map((r) => (
            <tr key={rowKey(r)} onClick={onRowClick ? () => onRowClick(r) : undefined}
              className={clsx(onRowClick && 'cursor-pointer', rowClassName?.(r))}>
              {cols.map((c) => (
                <td key={c.key} className={clsx( c.align === 'right' ? 'text-right tabular-nums' : c.align === 'center' ? 'text-center' : '', c.className)}>{c.render(r)}</td>
              ))}
            </tr>
          ))}
        </tbody>
      </table>
    </div>
    </>
  )
}

/** PMP-style pager: "Displaying 1 - 25 of N", First/Previous 1 2 3 … Next/Last, rows per page. */
export function Pager({ page, pageSize, total, onPage, onPageSize, bottom }: {
  page: number; pageSize: number; total: number; onPage: (p: number) => void; onPageSize?: (n: number) => void; bottom?: boolean
}) {
  const pages = Math.max(1, Math.ceil(total / pageSize))
  const from = total ? (page - 1) * pageSize + 1 : 0
  const to = Math.min(page * pageSize, total)
  const start = Math.max(1, Math.min(page - 4, pages - 9))
  const nums = Array.from({ length: Math.min(10, pages) }, (_, i) => start + i)
  const btn = 'h-8 min-w-[32px] rounded-lg px-2 text-[13px] font-medium transition disabled:cursor-default disabled:opacity-40'
  const plain = 'text-slate-600 hover:bg-slate-100 dark:text-slate-300 dark:hover:bg-slate-800'
  return (
    <div className={clsx('flex items-center justify-end gap-1 px-3 py-2 text-[13px] sm:px-4',
      bottom && 'sticky bottom-0 z-10 border-t border-slate-200 bg-white/95 shadow-[0_-4px_12px_-6px_rgba(16,24,40,.15)] backdrop-blur dark:border-slate-800 dark:bg-slate-900/95')}>
      <span className="mr-auto whitespace-nowrap text-slate-500">Showing <span className="font-medium text-slate-900 dark:text-white">{from.toLocaleString()}–{to.toLocaleString()}</span> of <span className="font-medium text-slate-900 dark:text-white">{total.toLocaleString()}</span></span>
      {onPageSize && (
        <select aria-label="Rows per page" className="input mr-2 hidden h-8 w-auto py-0 text-[13px] sm:block" value={pageSize} onChange={(e) => onPageSize(Number(e.target.value))}>
          {[25, 50, 100, 200].map((n) => <option key={n} value={n}>{n} per page</option>)}
        </select>
      )}
      <button className={clsx(btn, plain, 'hidden sm:inline-block')} disabled={page <= 1} onClick={() => onPage(1)}>First</button>
      <button className={clsx(btn, plain)} disabled={page <= 1} onClick={() => onPage(page - 1)} aria-label="Previous page"><span className="sm:hidden">‹</span><span className="hidden sm:inline">Previous</span></button>
      {nums.map((n) => (
        <button key={n} onClick={() => onPage(n)} aria-current={n === page ? 'page' : undefined}
          className={clsx(btn, 'hidden sm:inline-block', n === page ? 'bg-brand-600 text-white' : plain)}>{n}</button>
      ))}
      <span className="px-1 text-slate-500 sm:hidden">{page} / {pages}</span>
      <button className={clsx(btn, plain)} disabled={page >= pages} onClick={() => onPage(page + 1)} aria-label="Next page"><span className="sm:hidden">›</span><span className="hidden sm:inline">Next</span></button>
      <button className={clsx(btn, plain, 'hidden sm:inline-block')} disabled={page >= pages} onClick={() => onPage(pages)}>Last</button>
    </div>
  )
}

/** Client-side paging helper for lists that are already fully loaded. */
export function paginate<T>(rows: T[], page: number, size: number) {
  return rows.slice((page - 1) * size, page * size)
}

/**
 * Search as you type: applies the filters shortly after the user stops typing or picks a value (no Search button).
 * Typing waits 350 ms so each key press doesn't start a new search; dropdowns and dates apply straight away.
 */
export function useLiveSearch<T>(draft: T, apply: () => void, typingKeys: (keyof T)[] = []) {
  const first = useRef(true)
  const prev = useRef(draft)
  const applyRef = useRef(apply)
  applyRef.current = apply
  const key = JSON.stringify(draft)
  useEffect(() => {
    if (first.current) { first.current = false; prev.current = draft; return }
    const typed = typingKeys.some((k) => prev.current[k] !== draft[k])
    prev.current = draft
    const t = setTimeout(() => applyRef.current(), typed ? 350 : 0)
    return () => clearTimeout(t)
  }, [key]) // eslint-disable-line react-hooks/exhaustive-deps
}

/**
 * Filter bar above a list: one compact row (main search field, Filters button, Reset, exports).
 * The other filters open underneath on demand, on every screen size; the choice is remembered per page.
 * Results update as you type.
 */
export function SearchPanel({ children, onSubmit, buttons, exports, active }: {
  children: ReactNode; onSubmit?: () => void; buttons?: ReactNode; exports?: ReactNode
  /** How many of the extra filters are in use; counted from the fields when not given. */
  active?: number
}) {
  // Ignore the background 5 s checks (day counter, breaks) so the spinner means "your search is loading".
  const searching = useIsFetching({ predicate: (q) => !['today-me', 'breaks-me', 'me', 'today-team'].includes(String(q.queryKey[0])) }) > 0
  const key = `prs-filters-open:${useLocation().pathname}`
  const [open, setOpen] = useState(() => { try { return localStorage.getItem(key) === '1' } catch { return false } })
  const toggle = () => setOpen((o) => { try { localStorage.setItem(key, o ? '0' : '1') } catch { /* private mode */ } return !o })
  const [first, ...more] = Children.toArray(children)
  // Count the extra filters that have a value (text typed, option picked) so a closed panel still says "2 in use".
  const extra = useRef<HTMLDivElement>(null)
  const [counted, setCounted] = useState(0)
  useLayoutEffect(() => {
    const box = extra.current
    const n = [...(box?.querySelectorAll<HTMLInputElement>('input:not([type=checkbox]):not([type=hidden])') ?? [])].filter((el) => el.value.trim() !== '').length
      + [...(box?.querySelectorAll<HTMLSelectElement>('select') ?? [])].filter((el) => el.selectedIndex > 0).length
      + (extra.current?.querySelectorAll('[data-combobox-value="set"]').length ?? 0)
    if (n !== counted) setCounted(n)
  })
  const inUse = active ?? counted
  return (
    <form onSubmit={(e) => { e.preventDefault(); onSubmit?.() }} className="card mb-4 p-3">
      <div className="flex flex-wrap items-end gap-2">
        {first && <div className="w-full min-w-0 sm:w-72">{first}</div>}
        {more.length > 0 && (
          <button type="button" onClick={toggle} aria-expanded={open}
            className={clsx('btn-secondary', (open || inUse > 0) && 'border-brand-500 text-brand-700 dark:text-white')}>
            <SlidersHorizontal className="h-4 w-4" /> Filters
            {inUse > 0 && <span className="rounded-full bg-brand-600 px-1.5 text-[11px] font-semibold leading-5 text-white">{inUse}</span>}
            <ChevronDown className={clsx('h-4 w-4 transition', open && 'rotate-180')} />
          </button>
        )}
        {buttons}
        {searching && <Spinner className="mb-2.5 h-5 w-5 text-brand-600" />}
        {exports && <div className="ml-auto flex gap-2">{exports}</div>}
      </div>
      <div ref={extra} className={clsx('mt-3 grid gap-x-4 gap-y-3 border-t border-slate-100 pt-3 sm:grid-cols-2 lg:grid-cols-3 2xl:grid-cols-4 dark:border-slate-800', !open && 'hidden')}>
        {more}
      </div>
    </form>
  )
}

/** KPI tile in DDD colours. */
export function StatTile({ label, value, sub, icon, tone = 'navy' }: { label: string; value: ReactNode; sub?: ReactNode; icon?: ReactNode; tone?: 'navy' | 'steel' | 'green' | 'amber' | 'red' }) {
  const bar = { navy: 'bg-brand-600', steel: 'bg-slate-500', green: 'bg-emerald-600', amber: 'bg-amber-500', red: 'bg-accent' }[tone]
  return (
    <div className="card relative overflow-hidden px-4 py-3">
      <div className="flex items-center justify-between gap-3">
        <div className="min-w-0">
          <p className="text-[12.5px] font-medium leading-tight text-slate-500 sm:truncate">{label}</p>
          <p className="mt-1 text-[22px] font-semibold leading-tight tracking-tight tabular-nums text-slate-900 dark:text-white">{value}</p>
          {sub && <div className="mt-0.5 line-clamp-2 text-[11.5px] text-slate-500 sm:truncate">{sub}</div>}
        </div>
        {icon && <span className={clsx('hidden h-9 w-9 shrink-0 sm:flex items-center justify-center rounded-lg text-white shadow-sm [&>svg]:h-[18px] [&>svg]:w-[18px]', bar)}>{icon}</span>}
      </div>
    </div>
  )
}
