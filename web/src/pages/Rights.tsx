import { firstName } from '../lib/format'
import { useEffect, useMemo, useState } from 'react'
import { useNavigate, useParams } from 'react-router-dom'
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { Check, Eye, Search, ShieldCheck } from 'lucide-react'
import { api, ApiError, type Lookups, type Permission, type Rights, type Role } from '../api/client'
import { Loading, clsx, useToast, Spinner } from '../components/ui'

type Meta = { p: Permission; label: string; desc: string; menu?: string }
const GROUPS: { title: string; items: Meta[] }[] = [
  { title: 'Manage Productivity', items: [
    { p: 'CreateProductivity', label: 'Create own productivity', desc: 'Log their own work. It goes to their supervisor for approval.', menu: 'Productivity · Create Productivity' },
    { p: 'CreateForOthers', label: 'Create & edit for other employees', desc: 'Enter or correct productivity for the people they manage.', menu: 'Create Productivity (for others)' },
    { p: 'ApproveProductivity', label: 'Approve / reject entries', desc: 'Approve or reject entries in the grid or on the Approvals page.', menu: 'Approvals' },
    { p: 'ViewTeamToday', label: 'See the live Today board', desc: "Who is working now and each person's hours today.", menu: 'Today (live)' },
  ] },
  { title: 'Employee Management', items: [
    { p: 'ManageEmployees', label: 'Manage employees', desc: 'Add/edit employees, lock/unlock, change passwords, laptops.', menu: 'Employee' },
    { p: 'AssignProjects', label: 'Assign employees to projects', desc: 'Decide who can log work on which project.', menu: 'Assign to Projects' },
  ] },
  { title: 'Project Management', items: [
    { p: 'ManageProjects', label: 'Manage projects, tasks & targets', desc: 'Create projects, tasks, subtasks, unit types and targets.', menu: 'Projects' },
  ] },
  { title: 'Reports & Administration', items: [
    { p: 'ViewReports', label: 'See dashboard & reports', desc: 'Dashboard, reports and Excel/PDF exports for what they can see.', menu: 'Dashboard · Productivity Reports' },
    { p: 'ViewAuditLog', label: 'See the audit log', desc: 'Who changed what, and when.', menu: 'Audit Log' },
    { p: 'ManageRights', label: 'Manage rights', desc: "Change other people's roles, rights and project access.", menu: 'Rights (on Employee page)' },
  ] },
]
const ALL = GROUPS.flatMap((g) => g.items.map((i) => i.p))
const DEFAULTS: Record<Role, Permission[]> = {
  Admin: ALL,
  Supervisor: ['CreateProductivity', 'CreateForOthers', 'ApproveProductivity', 'ViewTeamToday', 'ManageEmployees', 'AssignProjects', 'ViewReports'],
  Employee: ['CreateProductivity', 'ViewReports'],
}
const ROLE_INFO: Record<Role, string> = {
  Employee: 'Logs and sees only their own work.',
  Supervisor: 'Manages a team: entries, approvals, employees and assignments.',
  Admin: 'Everything, for everyone. Rights cannot be limited.',
}

/** "Employee Rights | Name": role, individual rights and project access, with a live preview of their menu. */
export default function RightsPage() {
  const { id } = useParams()
  const nav = useNavigate()
  const qc = useQueryClient()
  const toast = useToast()
  const rights = useQuery({ queryKey: ['rights', id], queryFn: () => api.get<Rights>(`/api/employees/${id}/rights`) })
  const lookups = useQuery({ queryKey: ['lookups'], queryFn: () => api.get<Lookups>('/api/lookups') })
  const [role, setRole] = useState<Role>('Employee')
  const [useDefaults, setUseDefaults] = useState(true)
  const [perms, setPerms] = useState<Permission[]>([])
  const [limit, setLimit] = useState(false)
  const [projects, setProjects] = useState<number[]>([])
  const [q, setQ] = useState('')

  useEffect(() => {
    const r = rights.data
    if (!r) return
    setRole(r.role); setUseDefaults(r.usesRoleDefaults); setPerms(r.permissions); setLimit(r.projectIds.length > 0); setProjects(r.projectIds)
  }, [rights.data])

  const effective = role === 'Admin' ? ALL : useDefaults ? DEFAULTS[role] : perms
  const pickRole = (r: Role) => { setRole(r); if (useDefaults || r === 'Admin') setPerms(DEFAULTS[r]) }
  const toggle = (p: Permission) => { setUseDefaults(false); setPerms((x) => (x.includes(p) ? x.filter((y) => y !== p) : [...x, p])) }
  const allProjects = (lookups.data?.projects ?? []).filter((p) => !p.isInternal)
  const shownProjects = useMemo(() => allProjects.filter((p) => !q || p.name.toLowerCase().includes(q.toLowerCase())), [allProjects, q])

  const save = useMutation({
    mutationFn: () => api.put<Rights>(`/api/employees/${id}/rights`, {
      role, useRoleDefaults: useDefaults && role !== 'Admin', permissions: effective, projectIds: role !== 'Admin' && limit ? projects : [],
    }),
    onSuccess: (r) => {
      qc.invalidateQueries({ queryKey: ['employees'] }); qc.invalidateQueries({ queryKey: ['rights', id] })
      toast.success(`Rights saved for ${firstName(r.fullName)}`, ['They will see the change the next time their page loads.'])
      nav('/employee')
    },
    onError: toast.error,
  })

  if (rights.isLoading) return <div className="card"><Loading rows={8} /></div>
  if (!rights.data) return <p className="text-accent">{(rights.error as ApiError)?.message ?? 'Not found'}</p>
  const r = rights.data

  return (
    <section className="card overflow-hidden">
      <header className="flex flex-wrap items-center gap-3 border-b border-slate-100 dark:border-slate-800 px-5 py-3">
        <div className="min-w-0 flex-1">
          <h2 className="text-lg font-semibold text-slate-900 dark:text-white">Employee Rights | {r.fullName} ({r.code})</h2>
          <p className="text-xs text-slate-500">Choose a role, adjust individual rights, and optionally limit them to certain projects.</p>
        </div>
        <button className="btn-secondary" onClick={() => nav('/employee')}>Cancel</button>
        <button className="btn-primary px-6" disabled={save.isPending} onClick={() => save.mutate()}>{save.isPending ? <Spinner /> : <ShieldCheck className="h-4 w-4" />} {save.isPending ? 'Saving…' : 'Save'}</button>
      </header>

      <div className="grid gap-6 p-5 xl:grid-cols-[1fr_300px]">
        <div className="space-y-6">
          {/* 1. Role */}
          <div>
            <h3 className="mb-2 text-sm font-bold text-slate-700 dark:text-slate-200">1. Role</h3>
            <div className="grid gap-2 sm:grid-cols-3">
              {(['Employee', 'Supervisor', 'Admin'] as Role[]).map((x) => (
                <button key={x} type="button" onClick={() => pickRole(x)}
                  className={clsx('rounded-lg border-2 p-3 text-left transition', role === x ? 'border-brand-600 bg-brand-50 dark:bg-slate-800' : 'border-slate-200 hover:border-brand-500/50 dark:border-slate-700')}>
                  <span className="flex items-center justify-between text-sm font-bold text-slate-900 dark:text-white">{x}{role === x && <Check className="h-4 w-4 text-brand-600" />}</span>
                  <span className="mt-1 block text-xs text-slate-500">{ROLE_INFO[x]}</span>
                </button>
              ))}
            </div>
          </div>

          {/* 2. Rights */}
          <div>
            <div className="mb-2 flex flex-wrap items-center gap-3">
              <h3 className="text-sm font-bold text-slate-700 dark:text-slate-200">2. Rights</h3>
              {role !== 'Admin' && (
                <label className="flex items-center gap-2 text-xs text-slate-600 dark:text-slate-300">
                  <input type="checkbox" className="rounded border-slate-300" checked={useDefaults} onChange={(e) => { setUseDefaults(e.target.checked); if (e.target.checked) setPerms(DEFAULTS[role]) }} />
                  Use the standard rights for {role}
                </label>
              )}
            </div>
            <div className="grid gap-4 md:grid-cols-2">
              {GROUPS.map((g) => (
                <fieldset key={g.title} className="overflow-hidden rounded-lg border border-slate-200 dark:border-slate-700">
                  <legend className="sr-only">{g.title}</legend>
                  <p className="bg-slate-50 px-3 py-2 text-[11.5px] font-semibold uppercase tracking-wide text-slate-500 dark:bg-slate-800">{g.title}</p>
                  <div className="divide-y divide-slate-100 dark:divide-slate-800">
                    {g.items.map((i) => {
                      const on = effective.includes(i.p)
                      return (
                        <label key={i.p} className={clsx('flex cursor-pointer gap-3 px-3 py-2.5', role === 'Admin' && 'cursor-default opacity-80')}>
                          <input type="checkbox" className="mt-0.5 rounded border-slate-300" checked={on} disabled={role === 'Admin'} onChange={() => toggle(i.p)} />
                          <span><span className="block text-[13px] font-semibold text-slate-800 dark:text-slate-100">{i.label}</span><span className="block text-xs text-slate-500">{i.desc}</span></span>
                        </label>
                      )
                    })}
                  </div>
                </fieldset>
              ))}
            </div>
          </div>

          {/* 3. Projects */}
          <div>
            <h3 className="mb-2 text-sm font-bold text-slate-700 dark:text-slate-200">3. Projects they can work with</h3>
            {role === 'Admin' ? <p className="text-sm text-slate-500">Admins see all projects.</p> : (
              <div className="space-y-3">
                <div className="flex flex-wrap gap-4 text-sm">
                  <label className="flex items-center gap-2"><input type="radio" checked={!limit} onChange={() => setLimit(false)} /> All projects for their team / assignments</label>
                  <label className="flex items-center gap-2"><input type="radio" checked={limit} onChange={() => setLimit(true)} /> Only these projects</label>
                </div>
                {limit && (
                  <div className="overflow-hidden rounded-lg border border-slate-200 dark:border-slate-700">
                    <div className="flex items-center gap-2 border-b border-slate-100 p-2 dark:border-slate-800">
                      <div className="relative flex-1"><Search className="pointer-events-none absolute left-2.5 top-2.5 h-4 w-4 text-slate-400" /><input className="input pl-8" placeholder="Search projects…" value={q} onChange={(e) => setQ(e.target.value)} /></div>
                      <span className="whitespace-nowrap text-xs font-semibold text-slate-500">{projects.length} selected</span>
                    </div>
                    <ul className="max-h-72 divide-y divide-slate-100 overflow-y-auto dark:divide-slate-800">
                      {shownProjects.map((p) => (
                        <li key={p.id}>
                          <label className="flex cursor-pointer items-center gap-3 px-3 py-2 text-[13px] hover:bg-brand-50 dark:hover:bg-slate-800">
                            <input type="checkbox" className="rounded border-slate-300" checked={projects.includes(p.id)}
                              onChange={() => setProjects((x) => (x.includes(p.id) ? x.filter((y) => y !== p.id) : [...x, p.id]))} />
                            {p.name}
                          </label>
                        </li>
                      ))}
                    </ul>
                    <p className="border-t border-slate-100 px-3 py-2 text-xs text-slate-500 dark:border-slate-800">They will see entries, reports and people only for these projects (plus their own work and Company Downtime).</p>
                  </div>
                )}
              </div>
            )}
          </div>
        </div>

        {/* Preview */}
        <aside className="h-fit overflow-hidden rounded-lg bg-white shadow-sm ring-1 ring-black/5 xl:sticky xl:top-4 dark:bg-slate-900 dark:ring-white/10">
          <p className="flex items-center gap-2 bg-slate-50 px-3 py-2.5 text-sm font-semibold text-slate-700 dark:bg-slate-800 dark:text-slate-200"><Eye className="h-4 w-4" /> What they will see</p>
          <ul className="space-y-1.5 p-3">
            {GROUPS.flatMap((g) => g.items).filter((i) => effective.includes(i.p) && i.menu).map((i) => (
              <li key={i.p} className="rounded-md bg-brand-50 px-3 py-1.5 text-center text-xs font-medium text-brand-700 dark:bg-slate-800 dark:text-slate-200">{i.menu}</li>
            ))}
            {effective.length === 0 && <li className="text-xs text-slate-500">Nothing except Change Password.</li>}
          </ul>
          <p className="border-t border-slate-100 px-3 py-2 text-xs text-slate-600 dark:border-slate-800 dark:text-slate-300">
            Projects: <b>{role === 'Admin' || !limit ? 'All' : `${projects.length} selected`}</b>
          </p>
        </aside>
      </div>
    </section>
  )
}
