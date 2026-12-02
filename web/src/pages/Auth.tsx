import { useEffect, useState } from 'react'
import { useMutation, useQuery } from '@tanstack/react-query'
import { useNavigate, useParams } from 'react-router-dom'
import { ArrowLeft, Check, Eye, EyeOff, KeyRound, LogIn, Send } from 'lucide-react'
import { api, ApiError, type Employee, type Me } from '../api/client'
import { Field, useToast, Spinner } from '../components/ui'
import { useAuth } from '../lib/auth'
import { firstName } from '../lib/format'

/** "Africa/Nairobi" -> "Nairobi", "Asia/Phnom_Penh" -> "Phnom Penh" (the visitor's own time zone). */
export const localPlace = () => {
  const tz = Intl.DateTimeFormat().resolvedOptions().timeZone || ''
  return tz.split('/').pop()?.replace(/_/g, ' ') || tz
}

function LiveClock() {
  const place = localPlace()
  const [now, setNow] = useState(new Date())
  useEffect(() => { const t = setInterval(() => setNow(new Date()), 1000); return () => clearInterval(t) }, [])
  return (
    <div>
      <p className="font-mono text-5xl font-semibold tabular-nums tracking-tight">{now.toLocaleTimeString('en-GB')}</p>
      <p className="mt-1 text-sm text-white/70">{now.toLocaleDateString('en-GB', { weekday: 'long', day: 'numeric', month: 'long', year: 'numeric' })} · {place}</p>
    </div>
  )
}

/** Animated DDD "swoosh" lines in the brand colours. */
function Waves() {
  return (
    <svg className="pointer-events-none absolute inset-x-0 bottom-0 h-64 w-full opacity-60" viewBox="0 0 1200 300" preserveAspectRatio="none" aria-hidden>
      {[0, 1, 2].map((i) => (
        <path key={i} fill="none" stroke={i === 1 ? '#AB2B2B' : '#7B9DAD'} strokeWidth={i === 1 ? 3 : 1.5} strokeOpacity={i === 1 ? 0.9 : 0.5}>
          <animate attributeName="d" dur={`${9 + i * 3}s`} repeatCount="indefinite"
            values={`M0 ${200 - i * 30} C 300 ${120 - i * 20}, 700 ${90 + i * 10}, 1200 ${170 - i * 25};
                     M0 ${180 - i * 30} C 300 ${160 - i * 20}, 700 ${60 + i * 10}, 1200 ${150 - i * 25};
                     M0 ${200 - i * 30} C 300 ${120 - i * 20}, 700 ${90 + i * 10}, 1200 ${170 - i * 25}`} />
        </path>
      ))}
    </svg>
  )
}

function Shell({ children, title, subtitle }: { children: React.ReactNode; title: string; subtitle: string }) {
  return (
    <div className="grid min-h-screen bg-white dark:bg-slate-950 lg:grid-cols-[1.05fr_1fr]">
      <section className="relative hidden overflow-hidden bg-gradient-to-br from-brand-600 via-brand-700 to-[#141f45] p-12 text-white lg:flex lg:flex-col">
        <Waves />
        <div className="relative flex items-center gap-3">
          <span className="rounded-lg bg-white px-2.5 py-1.5 shadow-sm"><img src="/ddd-logo.png" onError={(e) => { (e.target as HTMLImageElement).src = '/ddd-logo.svg' }} alt="DDD" className="h-8" /></span>
          <span className="text-sm font-medium text-white/80">Productivity Report System</span>
        </div>
        <div className="relative flex flex-1 items-center justify-center"><LiveClock /></div>
        <p className="relative text-xs text-white/50">© {new Date().getFullYear()} Digital Divide Data</p>
      </section>
      <main className="flex items-center justify-center px-6 py-10 sm:px-12">
        <div className="w-full max-w-sm">
          <img src="/ddd-logo.png" onError={(e) => { (e.target as HTMLImageElement).src = '/ddd-logo.svg' }} alt="DDD" className="mb-10 h-10 lg:hidden" />
          <h2 className="text-2xl font-semibold tracking-tight text-slate-900 dark:text-white">{title}</h2>
          {subtitle && <p className="mt-1.5 text-sm text-slate-500">{subtitle}</p>}
          <div className="mt-8">{children}</div>
        </div>
      </main>
    </div>
  )
}

function PasswordInput(props: React.InputHTMLAttributes<HTMLInputElement>) {
  const [show, setShow] = useState(false)
  return (
    <div className="relative">
      <input {...props} type={show ? 'text' : 'password'} className="input pr-10" />
      <button type="button" onClick={() => setShow((s) => !s)} className="absolute right-2 top-1/2 -translate-y-1/2 rounded p-1 text-slate-400 hover:text-slate-600" aria-label={show ? 'Hide password' : 'Show password'}>
        {show ? <EyeOff className="h-4 w-4" /> : <Eye className="h-4 w-4" />}
      </button>
    </div>
  )
}

export function LoginPage() {
  const { setMe } = useAuth()
  const [mode, setMode] = useState<'login' | 'reset'>('login')
  const [code, setCode] = useState('')
  const [password, setPassword] = useState('')
  const [remember, setRemember] = useState(false)
  const login = useMutation({ mutationFn: () => api.post<Me>('/api/auth/login', { code, password, remember }), onSuccess: setMe })
  const [who, setWho] = useState('')
  const [message, setMessage] = useState('')
  const ask = useMutation({ mutationFn: () => api.post('/api/auth/reset-request', { identifier: who, message }) })
  const errBox = 'alert-error'

  if (mode === 'reset') return (
    <Shell title="Reset password" subtitle="">
      {ask.isSuccess ? (
        <div className="space-y-5">
          <p className="flex items-start gap-2 rounded-lg border border-emerald-200 bg-emerald-50 px-3 py-3 text-sm text-emerald-700" role="status"><Check className="mt-0.5 h-4 w-4 shrink-0" /> Request sent. An admin will set a new password for you.</p>
          <button className="btn-secondary w-full" onClick={() => { setMode('login'); ask.reset(); setMessage('') }}><ArrowLeft className="h-4 w-4" /> Back to login</button>
        </div>
      ) : (
        <form className="space-y-5" onSubmit={(e) => { e.preventDefault(); ask.mutate() }}>
          <Field label="Employee ID or email"><input className="input" autoFocus required value={who} onChange={(e) => setWho(e.target.value)} placeholder="Employee ID or email" /></Field>
          <Field label="Message"><textarea className="input min-h-24 resize-y" required minLength={3} maxLength={500} value={message} onChange={(e) => setMessage(e.target.value)} placeholder="Tell the admin what happened" /></Field>
          {ask.error && <p className={errBox} role="alert">{(ask.error as ApiError).message}</p>}
          <button className="btn-primary w-full py-2.5 text-[15px]" disabled={ask.isPending}>{ask.isPending ? <Spinner /> : <Send className="h-4 w-4" />} {ask.isPending ? 'Sending…' : 'Send request'}</button>
          <button type="button" className="btn-ghost w-full" onClick={() => { setMode('login'); ask.reset() }}><ArrowLeft className="h-4 w-4" /> Back to login</button>
        </form>
      )}
    </Shell>
  )

  return (
    <Shell title="Login" subtitle="">
      <form className="space-y-5" onSubmit={(e) => { e.preventDefault(); login.mutate() }}>
        <Field label="Employee ID"><input className="input uppercase tracking-wide" autoComplete="username" autoFocus required value={code} onChange={(e) => setCode(e.target.value)} placeholder="Employee ID" /></Field>
        <Field label="Password"><PasswordInput autoComplete="current-password" required value={password} onChange={(e) => setPassword(e.target.value)} placeholder="Password" /></Field>
        <div className="flex items-center justify-between">
          <label className="flex cursor-pointer items-center gap-2 text-sm text-slate-600 dark:text-slate-300"><input type="checkbox" className="h-4 w-4 rounded border-slate-300 accent-brand-600" checked={remember} onChange={(e) => setRemember(e.target.checked)} /> Remember me</label>
          <button type="button" className="text-sm font-medium text-brand-600 hover:underline dark:text-sky-400" onClick={() => { setMode('reset'); setWho(code) }}>Forgot password?</button>
        </div>
        {login.error && <p className={errBox} role="alert">{(login.error as ApiError).message}</p>}
        <button className="btn-primary w-full py-2.5 text-[15px]" disabled={login.isPending}>{login.isPending ? <Spinner /> : <LogIn className="h-4 w-4" />} {login.isPending ? 'Signing in…' : 'Login'}</button>
      </form>
    </Shell>
  )
}

export function ChangePasswordPage({ forced }: { forced?: boolean }) {
  const { setMe, logout } = useAuth()
  const [cur, setCur] = useState('')
  const [pw, setPw] = useState('')
  const [pw2, setPw2] = useState('')
  const mismatch = pw2.length > 0 && pw !== pw2
  const change = useMutation({ mutationFn: () => api.post<Me>('/api/auth/change-password', { currentPassword: cur, newPassword: pw }), onSuccess: setMe })
  return (
    <Shell title={forced ? 'Set your own password' : 'Change Password'} subtitle={forced ? 'For security, replace the temporary password before continuing.' : 'At least 8 characters, with letters and numbers.'}>
      <form className="space-y-4" onSubmit={(e) => { e.preventDefault(); if (!mismatch) change.mutate() }}>
        <Field label={forced ? 'Temporary password' : 'Current password'}><PasswordInput autoComplete="current-password" required value={cur} onChange={(e) => setCur(e.target.value)} /></Field>
        <Field label="New password" hint="At least 8 characters, with letters and numbers."><PasswordInput autoComplete="new-password" required minLength={8} value={pw} onChange={(e) => setPw(e.target.value)} /></Field>
        <Field label="Repeat new password" error={mismatch ? 'Passwords do not match.' : undefined}><PasswordInput autoComplete="new-password" required value={pw2} onChange={(e) => setPw2(e.target.value)} /></Field>
        {change.error && <p className="alert-error" role="alert">{(change.error as ApiError).message}</p>}
        <button className="btn-primary w-full py-2.5" disabled={change.isPending || mismatch}>{change.isPending ? <Spinner /> : <KeyRound className="h-4 w-4" />} {change.isPending ? 'Saving…' : 'Save password'}</button>
        {forced && <button type="button" className="btn-ghost w-full" onClick={logout}>Logout</button>}
      </form>
    </Shell>
  )
}

/** "Change password | Name": inside the normal layout, same fields as PMP. */
export function AccountPasswordPage() {
  const { me, setMe } = useAuth()
  const [cur, setCur] = useState('')
  const [pw, setPw] = useState('')
  const [pw2, setPw2] = useState('')
  const [done, setDone] = useState(false)
  const mismatch = pw2.length > 0 && pw !== pw2
  const change = useMutation({
    mutationFn: () => api.post<Me>('/api/auth/change-password', { currentPassword: cur, newPassword: pw }),
    onSuccess: (m) => { setMe(m); setDone(true); setCur(''); setPw(''); setPw2('') },
  })
  const row = 'grid items-center gap-1 sm:grid-cols-[180px_1fr] sm:gap-3'
  return (
    <section className="card max-w-3xl overflow-hidden">
      <header className="border-b border-slate-100 dark:border-slate-800 px-5 py-3">
        <h2 className="text-lg font-semibold text-slate-900 dark:text-white">Change password | {me?.fullName}</h2>
      </header>
      <form className="space-y-3.5 p-5" onSubmit={(e) => { e.preventDefault(); setDone(false); if (!mismatch) change.mutate() }}>
        <div className={row}><label className="text-[13px] font-semibold text-slate-600 dark:text-slate-300">Current Password <span className="text-accent">*</span></label><div className="sm:w-80"><PasswordInput autoComplete="current-password" required value={cur} onChange={(e) => setCur(e.target.value)} /></div></div>
        <div className={row}><label className="text-[13px] font-semibold text-slate-600 dark:text-slate-300">New Password <span className="text-accent">*</span></label><div className="sm:w-80"><PasswordInput autoComplete="new-password" required minLength={4} value={pw} onChange={(e) => setPw(e.target.value)} /></div></div>
        <div className={row}><label className="text-[13px] font-semibold text-slate-600 dark:text-slate-300">Verify Password <span className="text-accent">*</span></label>
          <div className="sm:w-80"><PasswordInput autoComplete="new-password" required value={pw2} onChange={(e) => setPw2(e.target.value)} />{mismatch && <p className="mt-1 text-xs text-accent">Passwords do not match.</p>}</div></div>
        {change.error && <p className="alert-error sm:ml-[192px]" role="alert">{(change.error as ApiError).message}</p>}
        {done && <p className="rounded-lg border border-emerald-200 bg-emerald-50 px-3 py-2 text-sm text-emerald-700 sm:ml-[192px]" role="status">Password changed.</p>}
        <div className="sm:pl-[192px]"><button className="btn-primary px-6" disabled={change.isPending || mismatch}>{change.isPending ? <Spinner /> : <KeyRound className="h-4 w-4" />} {change.isPending ? 'Saving…' : 'Save'}</button></div>
      </form>
    </section>
  )
}

/** PMP "employee/change": Change password | Name — New Password + Verify Password, Save / Cancel. */
export function EmployeePasswordPage() {
  const { id } = useParams()
  const nav = useNavigate()
  const toast = useToast()
  const emp = useQuery({ queryKey: ['employee', id], queryFn: () => api.get<Employee>(`/api/employees/${id}`) })
  const [pw, setPw] = useState('')
  const [pw2, setPw2] = useState('')
  const mismatch = pw2.length > 0 && pw !== pw2
  const save = useMutation({
    mutationFn: () => api.post(`/api/employees/${id}/password`, { newPassword: pw }),
    onSuccess: () => { toast.success(`Password changed for ${firstName(emp.data?.fullName)}`); nav('/employee') },
  })
  const row = 'grid items-center gap-1 sm:grid-cols-[180px_1fr] sm:gap-3'
  return (
    <section className="card max-w-3xl overflow-hidden">
      <header className="border-b border-slate-100 dark:border-slate-800 px-5 py-3">
        <h2 className="text-lg font-semibold text-slate-900 dark:text-white">Change password | {emp.data ? `${emp.data.fullName} (${emp.data.code})` : '…'}</h2>
      </header>
      <form className="space-y-3.5 p-5" onSubmit={(e) => { e.preventDefault(); if (!mismatch && pw) save.mutate() }}>
        <div className={row}><label className="text-[13px] font-semibold text-slate-600 dark:text-slate-300">New Password <span className="text-accent">*</span></label>
          <div className="sm:w-80"><PasswordInput autoFocus autoComplete="new-password" required minLength={4} value={pw} onChange={(e) => setPw(e.target.value)} /></div></div>
        <div className={row}><label className="text-[13px] font-semibold text-slate-600 dark:text-slate-300">Verify Password <span className="text-accent">*</span></label>
          <div className="sm:w-80"><PasswordInput autoComplete="new-password" required value={pw2} onChange={(e) => setPw2(e.target.value)} />{mismatch && <p className="mt-1 text-xs text-accent">Passwords do not match.</p>}</div></div>
        {save.error && <p className="alert-error sm:ml-[192px]" role="alert">{(save.error as ApiError).message}</p>}
        <div className="flex gap-2 sm:pl-[192px]">
          <button className="btn-primary px-6" disabled={save.isPending || mismatch || !pw || pw !== pw2}>{save.isPending ? <Spinner /> : <KeyRound className="h-4 w-4" />} {save.isPending ? 'Saving…' : 'Save'}</button>
          <button type="button" className="btn-secondary" onClick={() => nav('/employee')}>Cancel</button>
        </div>
      </form>
    </section>
  )
}
