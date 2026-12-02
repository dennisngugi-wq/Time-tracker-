import { useEffect, useMemo, useRef, useState } from 'react'
import { useQuery } from '@tanstack/react-query'
import { Check, ChevronDown, Search, X } from 'lucide-react'
import { api, type LookupEmployee, type Lookups } from '../api/client'
import { clsx } from './ui'

export function useLookups() {
  return useQuery({ queryKey: ['lookups'], queryFn: () => api.get<Lookups>('/api/lookups'), staleTime: 5 * 60_000 })
}

/** Searchable employee picker. multiple=true lets a supervisor log the same work for several people at once. */
export function EmployeePicker({ employees, value, onChange, multiple, placeholder = 'Search name or ID…', disabled }: {
  employees: LookupEmployee[]; value: number[]; onChange: (ids: number[]) => void; multiple?: boolean; placeholder?: string; disabled?: boolean
}) {
  const [open, setOpen] = useState(false)
  const [q, setQ] = useState('')
  const [dept, setDept] = useState('')
  const [etype, setEtype] = useState('')
  const [up, setUp] = useState(false)
  const box = useRef<HTMLDivElement>(null)
  useEffect(() => {
    const h = (e: MouseEvent) => { if (box.current && !box.current.contains(e.target as Node)) setOpen(false) }
    document.addEventListener('mousedown', h)
    return () => document.removeEventListener('mousedown', h)
  }, [])
  const byId = useMemo(() => new Map(employees.map((e) => [e.id, e])), [employees])
  const depts = useMemo(() => [...new Set(employees.map((e) => e.department).filter(Boolean))] as string[], [employees])
  const filtered = useMemo(() => {
    const s = q.trim().toLowerCase()
    return employees.filter((e) => (!dept || e.department === dept) && (!etype || (etype === 'none' ? !e.employmentType : e.employmentType === etype)) && (!s || e.fullName.toLowerCase().includes(s) || e.code.toLowerCase().includes(s))).slice(0, 200)
  }, [employees, q, dept, etype])

  const toggle = (id: number) => {
    if (!multiple) { onChange([id]); setOpen(false); setQ(''); return }
    onChange(value.includes(id) ? value.filter((x) => x !== id) : [...value, id])
  }
  const selected = value.map((id) => byId.get(id)).filter(Boolean) as LookupEmployee[]

  return (
    <div ref={box} className="relative">
      <button type="button" disabled={disabled} onClick={(e) => {
        const r = e.currentTarget.getBoundingClientRect(); const below = window.innerHeight - r.bottom
        setUp(below < 380 && r.top > below); setOpen((o) => !o)
      }}
        className="input flex min-h-[38px] items-center gap-1.5 text-left">
        <div className="flex min-w-0 flex-1 flex-wrap gap-1">
          {selected.length === 0 && <span className="text-slate-400">{multiple ? 'Choose one or more employees' : 'Choose employee'}</span>}
          {!multiple && selected[0] && <span className="truncate">{selected[0].fullName} <span className="text-slate-400">· {selected[0].code}</span></span>}
          {multiple && selected.slice(0, 6).map((e) => (
            <span key={e.id} className="inline-flex items-center gap-1 rounded bg-brand-50 px-1.5 py-0.5 text-xs font-medium text-brand-700 dark:bg-brand-500/10 dark:text-brand-500">
              {e.fullName}
              <X className="h-3 w-3 cursor-pointer" onClick={(ev) => { ev.stopPropagation(); toggle(e.id) }} />
            </span>
          ))}
          {multiple && selected.length > 6 && <span className="text-xs text-slate-500">+{selected.length - 6} more</span>}
        </div>
        <ChevronDown className="h-4 w-4 shrink-0 text-slate-400" />
      </button>
      {open && (
        <div className={clsx('card absolute left-0 z-30 w-full overflow-hidden shadow-lg', up ? 'bottom-full mb-1' : 'top-full mt-1')}>
          <div className="flex gap-2 border-b border-slate-100 p-2 dark:border-slate-800">
            <div className="relative flex-1">
              <Search className="pointer-events-none absolute left-2.5 top-2.5 h-4 w-4 text-slate-400" />
              <input autoFocus className="input pl-8" placeholder={placeholder} value={q} onChange={(e) => setQ(e.target.value)} />
            </div>
            <select className="input w-36" value={etype} onChange={(e) => setEtype(e.target.value)} aria-label="Type">
              <option value="">All types</option><option value="FTE">FTE</option><option value="Consultant">Consultants</option><option value="Contractor">Contractors</option><option value="none">Not set</option>
            </select>
            {depts.length > 1 && (
              <select className="input w-36" value={dept} onChange={(e) => setDept(e.target.value)}>
                <option value="">All depts</option>
                {depts.map((d) => <option key={d}>{d}</option>)}
              </select>
            )}
          </div>
          {multiple && (
            <div className="flex gap-3 border-b border-slate-100 px-3 py-1.5 text-xs dark:border-slate-800">
              <button type="button" className="font-medium text-brand-600" onClick={() => onChange([...new Set([...value, ...filtered.map((e) => e.id)])])}>Select all shown ({filtered.length})</button>
              <button type="button" className="text-slate-500" onClick={() => onChange([])}>Clear</button>
            </div>
          )}
          <ul className="max-h-64 overflow-y-auto py-1">
            {filtered.length === 0 && <li className="px-3 py-6 text-center text-sm text-slate-500">No employees match</li>}
            {filtered.map((e) => (
              <li key={e.id}>
                <button type="button" onClick={() => toggle(e.id)} className="flex w-full items-center gap-2 px-3 py-1.5 text-left text-sm hover:bg-slate-50 dark:hover:bg-slate-800">
                  <span className={clsx('flex h-4 w-4 items-center justify-center rounded border', value.includes(e.id) ? 'border-brand-600 bg-brand-600 text-white' : 'border-slate-300 dark:border-slate-600')}>
                    {value.includes(e.id) && <Check className="h-3 w-3" />}
                  </span>
                  <span className="flex-1 truncate">{e.fullName}</span>
                  {e.employmentType && e.employmentType !== 'FTE' && <span className={clsx('rounded px-1.5 text-[10px] font-medium', e.employmentType === 'Consultant' ? 'bg-violet-50 text-violet-700 dark:bg-violet-500/10 dark:text-violet-300' : 'bg-amber-50 text-amber-700 dark:bg-amber-500/10 dark:text-amber-300')}>{e.employmentType}</span>}
                  <span className="text-xs tabular-nums text-slate-400">{e.code}</span>
                </button>
              </li>
            ))}
          </ul>
        </div>
      )}
    </div>
  )
}

/** Project / task / subtask cascading selects driven by the lookups. */
export function useCascade(lookups: Lookups | undefined, projectId: number | '', taskId: number | '') {
  const project = lookups?.projects.find((p) => p.id === projectId)
  const task = project?.tasks.find((t) => t.id === taskId)
  return { project, task, tasks: project?.tasks ?? [], subtasks: task?.subtasks ?? [] }
}
