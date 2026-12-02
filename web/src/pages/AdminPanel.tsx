import { useState } from 'react'
import { Link } from 'react-router-dom'
import { keepPreviousData, useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { Laptop, Globe, Lock, Search, ShieldCheck, ShieldPlus, Unlock, UserCog, Users, UserRound, X } from 'lucide-react'
import { api, EMPLOYMENT_TONE, ROLES, type CreatedEmployee, type Employee, type Paged, type Role } from '../api/client'
import { Combobox } from '../components/Combobox'
import { useLookups } from '../components/pickers'
import { Badge, Confirm, ErrorState, Field, Modal, Spinner, clsx, useToast } from '../components/ui'
import { Pager, Panel, PmpTable } from '../components/pmp'
import { useAuth } from '../lib/auth'
import { firstName } from '../lib/format'
import { ExcelIcon } from '../components/FileIcons'
import { PasswordRequests } from '../components/PasswordRequests'

type Counts = { admins: number; supervisors: number; employees: number; locked: number }
type View = 'Admin' | 'Supervisor' | 'Employee' | 'locked' | ''
type Seen = { employeeId: number; webSignIn: string | null; desktopSeen: string | null }
type BulkResult = { updated: number; skipped: { id: number; name: string; reason: string }[] }

/** "3 min ago", "Yesterday", "12 Nov" — short and readable. */
const ago = (iso: string | null | undefined) => {
  if (!iso) return null
  const t = new Date(iso.endsWith('Z') ? iso : iso + 'Z').getTime(), m = Math.round((Date.now() - t) / 60000)
  if (m < 1) return 'Just now'
  if (m < 60) return `${m} min ago`
  if (m < 24 * 60) return `${Math.round(m / 60)} h ago`
  if (m < 48 * 60) return 'Yesterday'
  if (m < 7 * 24 * 60) return `${Math.round(m / 1440)} days ago`
  return new Date(t).toLocaleDateString(undefined, { day: 'numeric', month: 'short', year: m > 300 * 1440 ? 'numeric' : undefined })
}
const initials = (n: string) => n.split(/[\s-]+/).filter(Boolean).slice(0, 2).map((w) => w[0]!.toUpperCase()).join('')
const AVATAR = { Admin: 'bg-violet-100 text-violet-700 dark:bg-violet-500/20 dark:text-violet-300', Supervisor: 'bg-brand-50 text-brand-700 dark:bg-brand-500/20 dark:text-brand-300', Employee: 'bg-slate-100 text-slate-600 dark:bg-slate-800 dark:text-slate-300' } as const
const ROLE_TONE = { Admin: 'violet', Supervisor: 'blue', Employee: 'slate' } as const
const ROLE_LABEL: Record<Role, string> = { Admin: 'Admin', Supervisor: 'Supervisor', Employee: 'User' }

/** Admins only: everyone's role at a glance, register new admins, promote or demote people in one place. */
export default function AdminPanelPage() {
  const { me } = useAuth()
  const qc = useQueryClient()
  const toast = useToast()
  const [view, setView] = useState<View>('Admin')
  const [q, setQ] = useState('')
  const [page, setPage] = useState(1)
  const [pageSize, setPageSize] = useState(25)
  const [sort, setSort] = useState('name')
  const [picked, setPicked] = useState<Set<number>>(new Set())
  const [bulkRole, setBulkRole] = useState<Role | null>(null)
  const [lockTarget, setLockTarget] = useState<Employee | null>(null)
  const [register, setRegister] = useState<{ code: string; fullName: string; email: string; role: Role } | null>(null)
  const [promote, setPromote] = useState<{ id: number | ''; role: Role } | null>(null)
  const [change, setChange] = useState<{ e: Employee; role: Role } | null>(null)
  const lookups = useLookups()

  const counts = useQuery({ queryKey: ['role-counts'], queryFn: () => api.get<Counts>('/api/employees/role-counts') })
  const params = { q: q.trim(), role: view === 'locked' ? '' : view, active: view === 'locked' ? false : view ? true : '', page, pageSize, sort }
  const list = useQuery({ queryKey: ['employees', 'admin-panel', params], queryFn: () => api.get<Paged<Employee>>('/api/employees', params), placeholderData: keepPreviousData })

  const rows = list.data?.items ?? []
  const ids = rows.map((e) => e.id).join(',')
  const seen = useQuery({ queryKey: ['last-seen', ids], queryFn: () => api.get<Seen[]>('/api/employees/last-seen', { ids }), enabled: !!ids, staleTime: 60_000 })
  const seenOf = (id: number) => seen.data?.find((x) => x.employeeId === id)
  const selectable = rows.filter((e) => e.id !== me?.id)
  const allPicked = selectable.length > 0 && selectable.every((e) => picked.has(e.id))
  const toggle = (id: number) => setPicked((p) => { const n = new Set(p); if (n.has(id)) n.delete(id); else n.add(id); return n })
  const toggleAll = () => setPicked((p) => { const n = new Set(p); selectable.forEach((e) => allPicked ? n.delete(e.id) : n.add(e.id)); return n })

  const refresh = () => ['employees', 'role-counts', 'lookups', 'supervisors', 'admins'].forEach((k) => qc.invalidateQueries({ queryKey: [k] }))
  const create = useMutation({
    mutationFn: () => api.post<CreatedEmployee>('/api/employees', { ...register!, department: null, position: null, supervisorId: null, timeZone: null, nightShift: false, employmentType: null }),
    onSuccess: (r) => {
      toast.success(`${firstName(r.employee.fullName)} registered as ${ROLE_LABEL[r.employee.role]}`, [`Sign-in: ${r.employee.code} · first password ${r.temporaryPassword} (they choose their own after signing in)`])
      setRegister(null); refresh()
    },
    onError: toast.error,
  })
  const setRole = useMutation({
    mutationFn: ({ id, role }: { id: number; role: Role }) => api.put<Employee>(`/api/employees/${id}/role`, { role }),
    onSuccess: (e) => { toast.success(`${firstName(e.fullName)} is now ${ROLE_LABEL[e.role] === 'Admin' ? 'an' : 'a'} ${ROLE_LABEL[e.role]}`); setChange(null); setPromote(null); refresh() },
    onError: toast.error,
  })

  const bulk = useMutation({
    mutationFn: (role: Role) => api.post<BulkResult>('/api/employees/roles', { employeeIds: [...picked], role }),
    onSuccess: (r, role) => {
      toast.success(`${r.updated} ${r.updated === 1 ? 'person is' : 'people are'} now ${ROLE_LABEL[role]}${r.updated === 1 ? '' : 's'}`, r.skipped.map((x) => `${x.name}: ${x.reason}`))
      setPicked(new Set()); setBulkRole(null); refresh()
    },
    onError: toast.error,
  })
  const lock = useMutation({
    mutationFn: (e: Employee) => api.post(`/api/employees/${e.id}/lock`, { locked: e.isActive }),
    onSuccess: (_, e) => { toast.success(`${firstName(e.fullName)} ${e.isActive ? 'locked' : 'unlocked'}`); setLockTarget(null); refresh() },
    onError: toast.error,
  })

  const c = counts.data
  const tiles: { v: View; label: string; n?: number; icon: typeof Users; tone: string }[] = [
    { v: 'Admin', label: 'Admins', n: c?.admins, icon: ShieldCheck, tone: 'text-violet-600' },
    { v: 'Supervisor', label: 'Supervisors', n: c?.supervisors, icon: UserCog, tone: 'text-brand-600' },
    { v: 'Employee', label: 'Users', n: c?.employees, icon: UserRound, tone: 'text-slate-600' },
    { v: 'locked', label: 'Locked', n: c?.locked, icon: Lock, tone: 'text-accent' },
    { v: '', label: 'Everyone', n: c ? c.admins + c.supervisors + c.employees + c.locked : undefined, icon: Users, tone: 'text-slate-600' },
  ]
  const people = (lookups.data?.employees ?? []).map((e) => ({ value: e.id, label: e.fullName, hint: e.code }))

  return (
    <div className="space-y-4">
      <PasswordRequests />
      <div className="grid grid-cols-2 gap-3 sm:grid-cols-3 lg:grid-cols-5">
        {tiles.map((t) => (
          <button key={t.label} type="button" onClick={() => { setView(t.v); setPage(1); setPicked(new Set()) }} aria-pressed={view === t.v}
            className={clsx('card flex items-center gap-3 p-4 text-left transition hover:shadow-md', view === t.v && 'ring-2 ring-brand-500')}>
            <t.icon className={clsx('h-6 w-6 shrink-0', t.tone)} />
            <span><span className="block text-2xl font-semibold tabular-nums text-slate-900 dark:text-white">{t.n ?? (counts.isLoading ? <Spinner /> : '—')}</span>
              <span className="text-xs text-slate-500">{t.label}</span></span>
          </button>
        ))}
      </div>

      <Panel title={`Users & Roles · ${tiles.find((t) => t.v === view)!.label}`} pad={false} actions={<>
        <button className="btn-secondary" onClick={() => api.download('/api/employees', { q: params.q, role: params.role, active: params.active, sort }, 'xlsx')}><ExcelIcon /> Excel</button>
        <button className="btn-secondary" onClick={() => setPromote({ id: '', role: 'Admin' })}><UserCog className="h-4 w-4" /> Change someone's role</button>
        <button className="btn-primary" onClick={() => setRegister({ code: '', fullName: '', email: '', role: 'Admin' })}><ShieldPlus className="h-4 w-4" /> Register admin</button>
      </>}>
        <div className="flex flex-wrap items-center gap-3 border-b border-slate-100 p-3 dark:border-slate-800">
          <div className="relative w-full sm:w-96">
            <Search className="pointer-events-none absolute left-3 top-1/2 h-4 w-4 -translate-y-1/2 text-slate-400" />
            <input className="input pl-9 pr-8" placeholder="Search name, Staff ID or email" value={q} onChange={(e) => { setQ(e.target.value); setPage(1) }} aria-label="Search people" />
            {q && <button type="button" className="absolute right-2 top-1/2 -translate-y-1/2 rounded p-1 text-slate-400 hover:text-slate-600" aria-label="Clear search" onClick={() => { setQ(''); setPage(1) }}><X className="h-4 w-4" /></button>}
          </div>
          {list.isFetching && !list.isLoading && <Spinner />}
          {picked.size > 0 && (
            <div className="flex flex-wrap items-center gap-2 rounded-lg bg-brand-50 px-3 py-1.5 text-sm dark:bg-slate-800" role="region" aria-label="Selected people">
              <span className="font-semibold">{picked.size} selected</span><span className="text-slate-400">·</span><span>Make them</span>
              {ROLES.map((r) => <button key={r} type="button" className="btn-secondary px-2.5 py-1 text-xs" onClick={() => setBulkRole(r)}>{ROLE_LABEL[r]}</button>)}
              <button type="button" className="text-xs text-slate-500 hover:underline" onClick={() => setPicked(new Set())}>Clear</button>
            </div>
          )}
        </div>
        {list.error ? <ErrorState error={list.error} /> : (
          <>
            <Pager page={page} pageSize={pageSize} total={list.data?.total ?? 0} onPage={setPage} onPageSize={(n) => { setPageSize(n); setPage(1) }} />
            <PmpTable<Employee> loading={list.isLoading} rows={rows} rowKey={(e) => e.id} sort={sort} onSort={(s) => { setSort(s); setPage(1) }}
              rowClassName={(e) => picked.has(e.id) ? '!bg-brand-50 dark:!bg-slate-800' : undefined} cols={[
              { key: 'name', header: 'Name', sortable: true, render: (e) => (
                <div className="flex items-center gap-3">
                  {e.id === me?.id ? <span className="w-4" /> : <input type="checkbox" className="h-4 w-4 accent-brand-600" checked={picked.has(e.id)} onChange={() => toggle(e.id)} aria-label={`Select ${e.fullName}`} />}
                  <span className={clsx('flex h-9 w-9 shrink-0 items-center justify-center rounded-full text-xs font-semibold', AVATAR[e.role])}>{initials(e.fullName)}</span>
                  <span className="min-w-0"><span className="block truncate font-medium text-slate-900 dark:text-white">{e.fullName}{e.id === me?.id && <span className="ml-1.5 text-xs font-normal text-slate-400">(you)</span>}</span>
                    <span className="block truncate text-xs text-slate-500">{e.email ?? 'No email'}</span></span>
                </div>) },
              { key: 'code', header: 'Staff ID', sortable: true, render: (e) => <span className="tabular-nums">{e.code}</span> },
              { key: 'dept', header: 'Department', render: (e) => e.department ?? <span className="text-slate-400">—</span> },
              { key: 'type', header: 'Type', render: (e) => e.employmentType ? <Badge tone={EMPLOYMENT_TONE[e.employmentType]}>{e.employmentType}</Badge> : <span className="text-slate-400">—</span> },
              { key: 'role', header: 'Role', sortable: true, render: (e) => e.id === me?.id
                ? <Badge tone={ROLE_TONE[e.role]}>{ROLE_LABEL[e.role]}</Badge>
                : <select className="input w-36 py-1 text-sm" value={e.role} aria-label={`Role for ${e.fullName}`} onChange={(ev) => setChange({ e, role: ev.target.value as Role })}>
                    {ROLES.map((r) => <option key={r} value={r}>{ROLE_LABEL[r]}</option>)}</select> },
              { key: 'seen', header: 'Last seen', render: (e) => {
                const s = seenOf(e.id), web = ago(s?.webSignIn), desk = ago(s?.desktopSeen)
                if (seen.isLoading) return <Spinner />
                if (!web && !desk) return <span className="text-xs text-slate-400">Never signed in</span>
                return <span className="flex flex-col gap-0.5 text-xs text-slate-600 dark:text-slate-300">
                  {web && <span className="inline-flex items-center gap-1" title="Last website sign-in"><Globe className="h-3.5 w-3.5 text-slate-400" />{web}</span>}
                  {desk && <span className="inline-flex items-center gap-1" title="Desktop app last reported"><Laptop className="h-3.5 w-3.5 text-slate-400" />{desk}</span>}
                </span>
              } },
              { key: 'status', header: 'Status', render: (e) => e.id === me?.id
                ? <Badge tone="green">Active</Badge>
                : <button type="button" onClick={() => setLockTarget(e)} title={e.isActive ? 'Click to lock' : 'Click to unlock'}
                    className={clsx('inline-flex items-center gap-1 rounded-md px-2 py-1 text-xs font-semibold', e.isActive ? 'text-emerald-700 hover:bg-emerald-50 dark:text-emerald-400' : 'text-accent hover:bg-red-50')}>
                    {e.isActive ? <><Unlock className="h-3.5 w-3.5" /> Active</> : <><Lock className="h-3.5 w-3.5" /> Locked</>}</button> },
              { key: 'a', header: '', align: 'right', render: (e) => e.id !== me?.id && e.role !== 'Admin' &&
                <Link to={`/employee/${e.id}/rights`} className="text-xs font-semibold text-brand-600 dark:text-sky-400 hover:underline">Rights</Link> },
            ]} />
            {selectable.length > 0 && <label className="flex items-center gap-2 border-t border-slate-100 px-3 py-2 text-xs text-slate-500 dark:border-slate-800">
              <input type="checkbox" className="h-4 w-4 accent-brand-600" checked={allPicked} onChange={toggleAll} /> Select everyone on this page</label>}
            {(list.data?.total ?? 0) > 0 && <Pager page={page} pageSize={pageSize} total={list.data!.total} onPage={setPage} onPageSize={(n) => { setPageSize(n); setPage(1) }} bottom />}
          </>
        )}
      </Panel>

      <Modal open={!!register} onClose={() => setRegister(null)} title="Register admin" footer={<>
        <button className="btn-secondary" onClick={() => setRegister(null)}>Cancel</button>
        <button className="btn-primary" form="register-admin" disabled={create.isPending}>{create.isPending && <Spinner />} Register</button>
      </>}>
        {register && (
          <form id="register-admin" className="space-y-4" onSubmit={(e) => { e.preventDefault(); create.mutate() }}>
            <Field label="Employee ID"><input className="input" required autoFocus placeholder="e.g. NBO2041" value={register.code} onChange={(e) => setRegister({ ...register, code: e.target.value })} /></Field>
            <Field label="Full name"><input className="input" required value={register.fullName} onChange={(e) => setRegister({ ...register, fullName: e.target.value })} /></Field>
            <Field label="Email"><input className="input" type="email" value={register.email} onChange={(e) => setRegister({ ...register, email: e.target.value })} /></Field>
            <Field label="Role"><select className="input" value={register.role} onChange={(e) => setRegister({ ...register, role: e.target.value as Role })}>
              <option value="Admin">Admin</option><option value="Supervisor">Supervisor</option></select></Field>
            <p className="text-xs text-slate-500">First password: the digits of the Employee ID. They choose their own when they first sign in.</p>
          </form>
        )}
      </Modal>

      <Modal open={!!promote} onClose={() => setPromote(null)} title="Change someone's role" overflowVisible footer={<>
        <button className="btn-secondary" onClick={() => setPromote(null)}>Cancel</button>
        <button className="btn-primary" disabled={!promote?.id || setRole.isPending} onClick={() => setRole.mutate({ id: promote!.id as number, role: promote!.role })}>{setRole.isPending && <Spinner />} Save</button>
      </>}>
        {promote && (
          <div className="space-y-4">
            <Field label="Person"><Combobox options={people.filter((p) => p.value !== me?.id)} value={promote.id} onChange={(v) => setPromote({ ...promote, id: v === '' ? '' : Number(v) })} placeholder={lookups.isLoading ? 'Loading…' : 'Search by name or ID'} /></Field>
            <Field label="New role"><select className="input" value={promote.role} onChange={(e) => setPromote({ ...promote, role: e.target.value as Role })}>
              {ROLES.map((r) => <option key={r} value={r}>{ROLE_LABEL[r]}</option>)}</select></Field>
          </div>
        )}
      </Modal>

      <Confirm open={!!bulkRole} title={bulkRole ? `Make ${picked.size} ${picked.size === 1 ? 'person' : 'people'} ${ROLE_LABEL[bulkRole]}${picked.size === 1 ? '' : 's'}?` : ''}
        message={bulkRole === 'Admin' ? 'Admins can see and change everything, including other admins.' : 'Their rights go back to the defaults for the new role.'}
        confirmLabel="Change roles" danger={bulkRole === 'Admin'} busy={bulk.isPending} onConfirm={() => bulkRole && bulk.mutate(bulkRole)} onClose={() => setBulkRole(null)} />
      <Confirm open={!!lockTarget} title={lockTarget ? `${lockTarget.isActive ? 'Lock' : 'Unlock'} ${firstName(lockTarget.fullName)}?` : ''}
        message={lockTarget?.isActive ? 'They can no longer sign in to the website or the desktop app.' : 'They can sign in again.'}
        confirmLabel={lockTarget?.isActive ? 'Lock' : 'Unlock'} danger={!!lockTarget?.isActive} busy={lock.isPending} onConfirm={() => lockTarget && lock.mutate(lockTarget)} onClose={() => setLockTarget(null)} />
      <Confirm open={!!change} title={change ? `Make ${firstName(change.e.fullName)} ${change.role === 'Admin' ? 'an' : 'a'} ${ROLE_LABEL[change.role]}?` : ''}
        message={change?.role === 'Admin' ? 'Admins can see and change everything, including other admins.' : change?.e.role === 'Admin' ? 'They lose admin access. Their rights go back to the defaults for the new role.' : 'Their rights go back to the defaults for the new role.'}
        confirmLabel="Change role" danger={change?.role === 'Admin' || change?.e.role === 'Admin'} busy={setRole.isPending}
        onConfirm={() => change && setRole.mutate({ id: change.e.id, role: change.role })} onClose={() => setChange(null)} />
    </div>
  )
}
