import { useEffect, useId, useMemo, useRef, useState } from 'react'
import { Check, ChevronsUpDown, Search } from 'lucide-react'
import { clsx } from './ui'

export type Option = { value: number | string; label: string; hint?: string; group?: string }

/** Modern searchable dropdown (type to filter, arrow keys + Enter), replacing the old plain selects. */
export function Combobox({ options, value, onChange, placeholder = 'Select…', disabled, emptyText = 'No matches', allowClear, allowCreate }: {
  options: Option[]; value: Option['value'] | '' | null; onChange: (v: Option['value'] | '') => void
  placeholder?: string; disabled?: boolean; emptyText?: string; allowClear?: boolean
  /** Lets the user add a value that is not in the list (typed text becomes the value), e.g. a new unit type. */
  allowCreate?: boolean
}) {
  const [open, setOpen] = useState(false)
  const [q, setQ] = useState('')
  const [active, setActive] = useState(0)
  const [up, setUp] = useState(false)
  const box = useRef<HTMLDivElement>(null)
  const list = useRef<HTMLUListElement>(null)
  const id = useId()
  useEffect(() => {
    const h = (e: MouseEvent) => { if (box.current && !box.current.contains(e.target as Node)) setOpen(false) }
    document.addEventListener('mousedown', h)
    return () => document.removeEventListener('mousedown', h)
  }, [])
  // A created value that is not (yet) in the options still shows as selected.
  const selected = options.find((o) => o.value === value) ?? (allowCreate && value !== '' && value != null ? { value, label: String(value) } : undefined)
  const filtered = useMemo(() => {
    const s = q.trim().toLowerCase()
    const list = s ? options.filter((o) => o.label.toLowerCase().includes(s) || o.hint?.toLowerCase().includes(s)) : options
    const exact = options.some((o) => o.label.toLowerCase() === s)
    return allowCreate && s && !exact ? [...list, { value: q.trim(), label: `Add "${q.trim()}"`, hint: 'new' }] : list
  }, [q, options, allowCreate])
  useEffect(() => setActive(0), [q, open])
  useEffect(() => { list.current?.children[active]?.scrollIntoView({ block: 'nearest' }) }, [active])

  const pick = (o: Option) => { onChange(o.value); setOpen(false); setQ('') }
  const onKey = (e: React.KeyboardEvent) => {
    if (e.key === 'ArrowDown') { e.preventDefault(); setOpen(true); setActive((a) => Math.min(a + 1, filtered.length - 1)) }
    else if (e.key === 'ArrowUp') { e.preventDefault(); setActive((a) => Math.max(a - 1, 0)) }
    else if (e.key === 'Enter' && open && filtered[active]) { e.preventDefault(); pick(filtered[active]) }
    else if (e.key === 'Escape') setOpen(false)
  }

  return (
    <div ref={box} className="relative" onKeyDown={onKey} data-combobox-value={value !== '' && value != null ? 'set' : 'empty'}>
      <button type="button" disabled={disabled} aria-haspopup="listbox" aria-expanded={open} aria-controls={id}
        onClick={(e) => {
          // Open downward; only flip up when there is not enough room below and more room above.
          const r = (e.currentTarget as HTMLElement).getBoundingClientRect()
          const below = window.innerHeight - r.bottom, above = r.top
          setUp(below < 340 && above > below)
          setOpen((o) => !o)
        }}
        className={clsx('input flex items-center gap-2 text-left', open && 'border-brand-500 ring-2 ring-brand-500/20')}>
        <span className={clsx('min-w-0 flex-1 truncate', !selected && 'text-slate-400')}>
          {selected ? selected.label : placeholder}
          {selected?.hint && <span className="ml-1.5 text-xs text-slate-400">{selected.hint}</span>}
        </span>
        <ChevronsUpDown className="h-4 w-4 shrink-0 text-slate-400" />
      </button>
      {open && (
        <div className={clsx('card absolute left-0 z-40 w-full min-w-[min(260px,calc(100vw-2rem))] overflow-hidden shadow-xl', up ? 'bottom-full mb-1' : 'top-full mt-1')}>
          <div className="relative border-b border-slate-100 p-2 dark:border-slate-800">
            <Search className="pointer-events-none absolute left-4 top-[18px] h-4 w-4 text-slate-400" />
            <input autoFocus className="input pl-8" placeholder="Type to search…" value={q} onChange={(e) => setQ(e.target.value)} />
          </div>
          <ul ref={list} id={id} role="listbox" className="max-h-72 overflow-y-auto py-1">
            {allowClear && value !== '' && value != null && !q && (
              <li><button type="button" onClick={() => { onChange(''); setOpen(false) }} className="w-full px-3 py-2 text-left text-sm text-slate-500 hover:bg-slate-50 dark:hover:bg-slate-800">Clear selection</button></li>
            )}
            {filtered.length === 0 && <li className="px-3 py-6 text-center text-sm text-slate-500">{emptyText}</li>}
            {filtered.map((o, i) => (
              <li key={String(o.value)} role="option" aria-selected={o.value === value}>
                <button type="button" onMouseEnter={() => setActive(i)} onClick={() => pick(o)}
                  className={clsx('flex w-full items-center gap-2 px-3 py-2 text-left text-sm', i === active ? 'bg-brand-50 dark:bg-slate-800' : '')}>
                  <Check className={clsx('h-4 w-4 shrink-0 text-brand-600', o.value === value ? 'opacity-100' : 'opacity-0')} />
                  <span className="min-w-0 flex-1 truncate">{o.label}</span>
                  {o.hint && <span className="shrink-0 text-xs text-slate-400">{o.hint}</span>}
                </button>
              </li>
            ))}
          </ul>
          <div className="border-t border-slate-100 px-3 py-1.5 text-[11px] text-slate-400 dark:border-slate-800">{filtered.length} of {options.length} · ↑↓ to move, Enter to choose</div>
        </div>
      )}
    </div>
  )
}
