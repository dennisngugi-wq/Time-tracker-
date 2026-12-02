import { useEffect, useRef, useState } from 'react'
import { Link, NavLink, Outlet, useLocation } from 'react-router-dom'
import { useIsFetching, useIsMutating, useQuery } from '@tanstack/react-query'
import {
  Activity, BarChart3, CheckSquare, ChevronDown, ClipboardList, FolderKanban, History, KeyRound, LayoutDashboard,
  LogOut, Menu, Moon, PlusCircle, Sun, UserPlus, Users, X,
  Timer, UserRound, ShieldCheck,
} from 'lucide-react'
import { api } from '../api/client'
import { useAuth } from '../lib/auth'
import { DayCounter } from './DayCounter'
import { BreakPrompt } from './BreakPrompt'
import { CurrentTask } from './CurrentTask'
import { clsx } from './ui'

type Op = { to: string; label: string; icon: typeof LayoutDashboard; show: boolean; badge?: number; end?: boolean }
type Section = { key: string; label: string; to: string; match: string[]; show: boolean; ops: { title: string; items: Op[] }[] }

/** Same structure as the PMP everyone knows (header, top menu, breadcrumbs, "Operations" panel), rebuilt properly. */
export default function Layout() {
  const { me, isSupervisor, can, logout } = useAuth()
  const loc = useLocation()
  const [drawer, setDrawer] = useState(false)
  useEffect(() => setDrawer(false), [loc.pathname])

  const { data: pwReq } = useQuery({
    queryKey: ['pw-requests-count'], queryFn: () => api.get<{ open: number }>('/api/password-requests/count'),
    enabled: me?.role === 'Admin', refetchInterval: 60_000,
  })
  const { data: pending } = useQuery({
    queryKey: ['pending-count'],
    queryFn: () => api.get<{ totals: { count: number } }>('/api/entries', { status: 'Pending', pageSize: 1 }),
    enabled: can('ApproveProductivity'), refetchInterval: 60_000,
  })

  const sections: Section[] = [
    { key: 'home', label: 'Home', to: '/', match: ['/'], show: true, ops: [
      { title: 'Overview', items: [
        { to: '/', label: 'Dashboard', icon: LayoutDashboard, show: true, end: true },
        { to: '/productivity/today', label: 'Today (live)', icon: Activity, show: isSupervisor },
        { to: '/productivity/attendance', label: 'Attendance', icon: Timer, show: true },
      ] },
    ] },
    { key: 'productivity', label: 'Productivity', to: '/productivity-entries', match: ['/productivity-entries', '/productivity'], show: true, ops: [
      { title: 'Manage Productivity Entries', items: [
        { to: '/productivity-entries', label: isSupervisor ? 'Productivity Entries' : 'My Productivity Entries', icon: ClipboardList, show: true, end: true },
        { to: '/productivity-entries/create', label: 'Create Productivity Entry', icon: PlusCircle, show: isSupervisor || !!me?.allowSelfEntry },
        { to: '/productivity-entries/approvals', label: 'Approvals', icon: CheckSquare, show: can('ApproveProductivity'), badge: pending?.totals.count },
        { to: '/productivity/today', label: 'Today (live)', icon: Activity, show: isSupervisor },
        { to: '/productivity/attendance', label: 'Attendance', icon: Timer, show: true },
      ] },
    ] },
    { key: 'employee', label: 'Employee', to: can('ManageEmployees') || can('ManageRights') ? '/employee' : '/employee/assign', match: ['/employee'], show: can('ManageEmployees') || can('ManageRights') || can('AssignProjects'), ops: [
      { title: 'Manage Employee', items: [
        { to: '/employee', label: 'Employee', icon: Users, show: true },
        { to: '/employee/assign', label: 'Assign to Projects', icon: UserPlus, show: true },
      ] },
    ] },
    { key: 'projects', label: 'Projects', to: '/projects', match: ['/projects'], show: can('ManageProjects') || can('AssignProjects'), ops: [
      { title: 'Manage Projects', items: [{ to: '/projects', label: 'Projects, Tasks & Subtasks', icon: FolderKanban, show: true }] },
    ] },
    { key: 'reports', label: 'Reports', to: '/reports', match: ['/reports'], show: can('ViewReports'), ops: [
      { title: 'Reports', items: [{ to: '/reports', label: isSupervisor ? 'Productivity Reports' : 'My Reports', icon: BarChart3, show: true }] },
    ] },
    { key: 'account', label: 'Account', to: '/account/password', match: ['/account'], show: false, ops: [{ title: 'Account', items: [{ to: '/account/profile', label: 'My Details', icon: UserRound, show: true }, { to: '/account/password', label: 'Change Password', icon: KeyRound, show: true }] }] },
    { key: 'admin', label: me?.role === 'Admin' ? 'Admin' : 'Audit', to: me?.role === 'Admin' ? '/admin/panel' : '/audit', match: ['/audit', '/admin'], show: can('ViewAuditLog') || me?.role === 'Admin', ops: [
      { title: 'Administration', items: [
        { to: '/admin/panel', label: 'Admin Panel', icon: ShieldCheck, show: me?.role === 'Admin', badge: pwReq?.open },
        { to: '/audit', label: 'Audit Log', icon: History, show: can('ViewAuditLog') },
      ] },
    ] },
  ]
  const visible = sections.filter((s) => s.show)
  const current = [...sections.filter((s) => s.show || s.key === 'account')].reverse().find((s) => s.match.some((m) => m === '/' ? loc.pathname === '/' : loc.pathname.startsWith(m))) ?? visible[0]
  const crumb = current.ops.flatMap((o) => o.items).find((i) => i.end ? loc.pathname === i.to : loc.pathname.startsWith(i.to))?.label

  // One sidebar, grouped like the PMP "Operations" panel everyone knows (same names, same places).
  const navGroups: { title: string; items: Op[] }[] = [
    { title: 'Overview', items: [
      { to: '/', label: 'Dashboard', icon: LayoutDashboard, show: true, end: true },
      { to: '/productivity/today', label: 'Today (live)', icon: Activity, show: can('ViewTeamToday') },
      { to: '/productivity/attendance', label: 'Attendance', icon: Timer, show: true },
    ] },
    { title: 'Productivity', items: [
      { to: '/productivity-entries', label: isSupervisor ? 'Productivity Entries' : 'My Productivity', icon: ClipboardList, show: true, end: true },
      { to: '/productivity-entries/create', label: 'Create Productivity', icon: PlusCircle, show: can('CreateForOthers') || (!!me?.allowSelfEntry && can('CreateProductivity')) },
      { to: '/productivity-entries/approvals', label: 'Approvals', icon: CheckSquare, show: can('ApproveProductivity'), badge: pending?.totals.count },
    ] },
    { title: 'People & Projects', items: [
      { to: '/employee', label: 'Employees', icon: Users, show: can('ManageEmployees') || can('ManageRights'), end: true },
      { to: '/employee/assign', label: 'Assign to Projects', icon: UserPlus, show: can('AssignProjects') },
      { to: '/projects', label: 'Projects', icon: FolderKanban, show: can('ManageProjects') || can('AssignProjects') },
    ] },
    { title: 'Insights', items: [
      { to: '/reports', label: isSupervisor ? 'Productivity Reports' : 'My Reports', icon: BarChart3, show: can('ViewReports') },
    ] },
    { title: 'Administration', items: [
      { to: '/admin/panel', label: 'Users & Roles', icon: ShieldCheck, show: me?.role === 'Admin', badge: pwReq?.open },
      { to: '/audit', label: 'Audit Log', icon: History, show: can('ViewAuditLog') },
    ] },
  ]
  const sidebar = (
    <div className="flex h-full flex-col">
      <Link to="/" className="flex items-center gap-3 px-5 pb-5 pt-5">
        <span className="rounded-lg bg-white px-2 py-1.5 shadow-sm"><img src="/ddd-logo.png" onError={(e) => { (e.target as HTMLImageElement).src = '/ddd-logo.svg' }} alt="DDD" className="h-6" /></span>
        <span className="leading-tight"><span className="block text-sm font-semibold text-white">Productivity</span><span className="block text-[11px] text-white/50">Report System</span></span>
      </Link>
      <nav className="flex-1 space-y-5 overflow-y-auto px-3 pb-4" aria-label="Main">
        {navGroups.map((g) => {
          const items = g.items.filter((i) => i.show)
          if (!items.length) return null
          return (
            <div key={g.title}>
              <p className="mb-1.5 px-3 text-[10.5px] font-semibold uppercase tracking-[0.08em] text-white/40">{g.title}</p>
              <ul className="space-y-0.5">
                {items.map((i) => (
                  <li key={i.to}>
                    <NavLink to={i.to} end={i.end}
                      className={({ isActive }) => clsx('group relative flex items-center gap-3 rounded-lg px-3 py-2 text-[13.5px] font-medium transition',
                        isActive ? 'bg-white/10 text-white before:absolute before:inset-y-1.5 before:left-0 before:w-[3px] before:rounded-r before:bg-accent' : 'text-white/70 hover:bg-white/5 hover:text-white')}>
                      <i.icon className="h-[18px] w-[18px] shrink-0 opacity-90" />
                      <span className="flex-1 truncate">{i.label}</span>
                      {!!i.badge && <span className="rounded-full bg-accent px-1.5 py-px text-[11px] font-semibold text-white">{i.badge}</span>}
                    </NavLink>
                  </li>
                ))}
              </ul>
            </div>
          )
        })}
      </nav>
      <div className="space-y-3 border-t border-white/10 p-3">
        <DayCounter />
        <CurrentTask />
      </div>
    </div>
  )

  return (
    <div className="min-h-screen bg-[#f5f7fb] dark:bg-slate-950">
      <TopLoadBar />
      <BreakPrompt />
      {/* ---------- Sidebar (desktop) ---------- */}
      <aside className="fixed inset-y-0 left-0 z-30 hidden w-64 bg-gradient-to-b from-brand-700 to-[#18213f] lg:block">{sidebar}</aside>

      <div className="flex min-h-screen flex-col lg:pl-64">
        {/* ---------- Top bar: where you are + you ---------- */}
        <header className="sticky top-0 z-20 border-b border-slate-200/80 bg-white/85 backdrop-blur dark:border-slate-800 dark:bg-slate-900/85">
          <div className="flex h-14 items-center gap-3 px-4 sm:px-6">
            <button className="btn-ghost -ml-1 p-2 lg:hidden" onClick={() => setDrawer(true)} aria-label="Open menu"><Menu className="h-5 w-5" /></button>
            <nav aria-label="Breadcrumb" className="min-w-0 flex-1">
              <ol className="flex items-center gap-1.5 truncate text-sm">
                <li className="hidden sm:block"><Link to="/" className="text-slate-500 hover:text-slate-900 dark:hover:text-white">Home</Link></li>
                {current.key !== 'home' && <><li className="hidden text-slate-300 sm:block">/</li><li className={clsx(crumb && crumb !== current.label ? 'hidden sm:block' : '')}><Link to={current.to} className={clsx(crumb && crumb !== current.label ? 'text-slate-500 hover:text-slate-900 dark:hover:text-white' : 'font-semibold text-slate-900 dark:text-white')}>{current.label}</Link></li></>}
                {crumb && crumb !== current.label && <><li className="hidden text-slate-300 sm:block">/</li><li className="truncate font-semibold text-slate-900 dark:text-white">{crumb}</li></>}
                {current.key === 'home' && !crumb && <li className="font-semibold text-slate-900 dark:text-white sm:hidden">Dashboard</li>}
              </ol>
            </nav>
            <UserMenu name={me?.fullName ?? ''} code={me?.code ?? ''} role={me?.role ?? ''} onLogout={logout} />
          </div>
        </header>

        <main className="w-full flex-1 px-3 py-4 sm:px-5 sm:py-5"><Outlet /></main>

        <footer className="px-6 py-4 text-center text-xs text-slate-400">
          © {new Date().getFullYear()} Digital Divide Data · Productivity Report System
        </footer>
      </div>

      {drawer && (
        <div className="fixed inset-0 z-40 lg:hidden">
          <div className="absolute inset-0 bg-slate-900/50 backdrop-blur-sm" onClick={() => setDrawer(false)} />
          <aside className="absolute inset-y-0 left-0 w-72 bg-gradient-to-b from-brand-700 to-[#18213f] shadow-2xl">
            <button className="absolute right-2 top-4 rounded-md p-1.5 text-white/70 hover:bg-white/10 hover:text-white" onClick={() => setDrawer(false)} aria-label="Close menu"><X className="h-5 w-5" /></button>
            {sidebar}
          </aside>
        </div>
      )}
    </div>
  )
}

function UserMenu({ name, code, role, onLogout }: { name: string; code: string; role: string; onLogout: () => void }) {
  const [open, setOpen] = useState(false)
  const [dark, setDark] = useState(() => document.documentElement.classList.contains('dark'))
  const ref = useRef<HTMLDivElement>(null)
  useEffect(() => {
    const h = (e: MouseEvent) => { if (ref.current && !ref.current.contains(e.target as Node)) setOpen(false) }
    document.addEventListener('mousedown', h)
    return () => document.removeEventListener('mousedown', h)
  }, [])
  const toggleTheme = () => {
    const next = !dark
    setDark(next)
    document.documentElement.classList.toggle('dark', next)
    try { localStorage.setItem('prs-theme', next ? 'dark' : 'light') } catch { /* ignore */ }
  }
  const initials = name.split(' ').map((p) => p[0]).slice(0, 2).join('')
  return (
    <div ref={ref} className="relative">
      <button onClick={() => setOpen((o) => !o)} className="flex items-center gap-2.5 rounded-full py-1 pl-1 pr-2 text-left transition hover:bg-slate-100 dark:hover:bg-slate-800" aria-label="Profile menu">
        <span className="flex h-8 w-8 items-center justify-center rounded-full bg-brand-600 text-xs font-semibold text-white">{initials}</span>
        <span className="hidden leading-tight md:block"><span className="block text-sm font-medium text-slate-900 dark:text-white">{name}</span><span className="block text-[11px] text-slate-500">{code} · {role}</span></span>
        <ChevronDown className="h-4 w-4 text-slate-400" />
      </button>
      {open && (
        <div className="absolute right-0 z-50 mt-2 w-64 overflow-hidden rounded-xl bg-white text-slate-700 shadow-xl ring-1 ring-black/5 dark:bg-slate-900 dark:text-slate-200">
          <div className="border-b border-slate-100 bg-brand-50 px-4 py-3 dark:border-slate-800 dark:bg-slate-800">
            <p className="font-semibold text-slate-900 dark:text-white">{name}</p>
            <p className="text-xs text-slate-500">{code} · {role}</p>
          </div>
          <Link to="/account/profile" onClick={() => setOpen(false)} className="flex items-center gap-2 px-4 py-2.5 text-sm hover:bg-slate-50 dark:hover:bg-slate-800"><UserRound className="h-4 w-4" /> My Details</Link>
          <Link to="/account/password" onClick={() => setOpen(false)} className="flex items-center gap-2 px-4 py-2.5 text-sm hover:bg-slate-50 dark:hover:bg-slate-800"><KeyRound className="h-4 w-4" /> Change Password</Link>
          <button onClick={toggleTheme} className="flex w-full items-center gap-2 px-4 py-2.5 text-sm hover:bg-slate-50 dark:hover:bg-slate-800">{dark ? <Sun className="h-4 w-4" /> : <Moon className="h-4 w-4" />} {dark ? 'Light mode' : 'Dark mode'}</button>
          <button onClick={onLogout} className="flex w-full items-center gap-2 border-t border-slate-100 px-4 py-2.5 text-sm text-accent hover:bg-red-50 dark:border-slate-800 dark:hover:bg-red-950/30"><LogOut className="h-4 w-4" /> Logout</button>
        </div>
      )}
    </div>
  )
}

/** Slim progress bar at the very top while anything loads or saves (instead of spinners). */
function TopLoadBar() {
  const busy = useIsFetching() + useIsMutating() > 0
  return <div aria-hidden className={clsx('loadbar fixed inset-x-0 top-0 z-[70] h-[3px] overflow-hidden transition-opacity duration-300', busy ? 'opacity-100' : 'opacity-0')} />
}
