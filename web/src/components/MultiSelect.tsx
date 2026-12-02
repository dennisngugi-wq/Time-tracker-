import { useEffect, useMemo, useRef, useState } from 'react'
import { Check, ChevronsUpDown, Search } from 'lucide-react'
import { clsx } from './ui'
import type { Option } from './Combobox'

/** Searchable multi-select (type to filter, tick several, Select all / Clear). Empty selection = "everything". */
export function MultiSelect({ options, value, onChange, placeholder = 'All', noun = 'selected' }: {
  options: Option[]; value: (number | string)[]; onChange: (v: (number | string)[]) => void; placeholder?: string; noun?: string
}) {
  const [open, setOpen] = useState(false)
  const [q, setQ] = useState('')
  const box = useRef<HTMLDivElement>(null)
  useEffect(() => {
    const h = (e: MouseEvent) => { if (box.current && !box.current.contains(e.target as Node)) setOpen(false) }
    document.addEventListener('mousedown', h)
    return () => document.removeEventListener('mousedown', h)
  }, [])
  const filtered = useMemo(() => {
    const s = q.trim().toLowerCase()
    return s ? options.filter((o) => o.label.toLowerCase().includes(s)) : options
  }, [q, options])
  const picked = new Set(value)
  const toggle = (v: number | string) => onChange(picked.has(v) ? value.filter((x) => x !== v) : [...value, v])
  const label = value.length === 0 ? placeholder : value.length === 1 ? (options.find((o) => o.value === value[0])?.label ?? `1 ${noun}`) : `${value.length} ${noun}`

  return (
    <div ref={box} className="relative">
      <button type="button" aria-haspopup="listbox" aria-expanded={open} onClick={() => setOpen((o) => !o)}
        className={clsx('input flex items-center gap-2 text-left', open && 'border-brand-500 ring-2 ring-brand-500/20')}>
        <span className={clsx('min-w-0 flex-1 truncate', value.length === 0 && 'text-slate-400')}>{label}</span>
        <ChevronsUpDown className="h-4 w-4 shrink-0 text-slate-400" />
      </button>
      {open && (
        <div className="card absolute left-0 top-full z-40 mt-1 w-full min-w-[min(300px,calc(100vw-2rem))] overflow-hidden shadow-xl">
          <div className="relative border-b border-slate-100 p-2 dark:border-slate-800">
            <Search className="pointer-events-none absolute left-4 top-[18px] h-4 w-4 text-slate-400" />
            <input autoFocus className="input pl-8" placeholder="Type to search…" value={q} onChange={(e) => setQ(e.target.value)} />
          </div>
          <div className="flex gap-3 border-b border-slate-100 px-3 py-1.5 text-xs font-medium dark:border-slate-800">
            <button type="button" className="text-brand-600 hover:underline" onClick={() => onChange([...new Set([...value, ...filtered.map((o) => o.value)])])}>Select all{q ? ' shown' : ''}</button>
            <button type="button" className="text-slate-500 hover:underline" onClick={() => onChange([])}>Clear</button>
          </div>
          <ul role="listbox" aria-multiselectable className="max-h-72 overflow-y-auto py-1">
            {filtered.length === 0 && <li className="px-3 py-6 text-center text-sm text-slate-500">No matches</li>}
            {filtered.map((o) => (
              <li key={String(o.value)} role="option" aria-selected={picked.has(o.value)}>
                <button type="button" onClick={() => toggle(o.value)} className="flex w-full items-center gap-2 px-3 py-2 text-left text-sm hover:bg-brand-50 dark:hover:bg-slate-800">
                  <span className={clsx('flex h-4 w-4 shrink-0 items-center justify-center rounded border', picked.has(o.value) ? 'border-brand-600 bg-brand-600 text-white' : 'border-slate-300')}>
                    {picked.has(o.value) && <Check className="h-3 w-3" />}
                  </span>
                  <span className="min-w-0 flex-1 truncate">{o.label}</span>
                  {o.hint && <span className="shrink-0 text-xs text-slate-400">{o.hint}</span>}
                </button>
              </li>
            ))}
          </ul>
          <div className="border-t border-slate-100 px-3 py-1.5 text-[11px] text-slate-400 dark:border-slate-800">{value.length} of {options.length} {noun}</div>
        </div>
      )}
    </div>
  )
}
