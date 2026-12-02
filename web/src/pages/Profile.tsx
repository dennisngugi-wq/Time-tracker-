import { useEffect, useState } from 'react'
import { useMutation } from '@tanstack/react-query'
import { Link } from 'react-router-dom'
import { Check, KeyRound, Lock, Save } from 'lucide-react'
import { api, ApiError, EMPLOYMENT_TONE, type Me } from '../api/client'
import { Badge, Field, Spinner } from '../components/ui'
import { useAuth } from '../lib/auth'

/** My profile: I edit my own name and email. Position, account type and employee type are set by an admin. */
export default function AccountProfilePage() {
  const { me, setMe } = useAuth()
  const [name, setName] = useState(me?.fullName ?? '')
  const [email, setEmail] = useState(me?.email ?? '')
  const [saved, setSaved] = useState(false)
  useEffect(() => { if (me) { setName(me.fullName); setEmail(me.email ?? ''); } }, [me])
  const save = useMutation({
    mutationFn: () => api.put<Me>('/api/auth/me/profile', { fullName: name, email: email || null }),
    onSuccess: (m) => { setMe(m); setSaved(true) },
  })
  if (!me) return null
  const initials = name.split(/\s+/).filter(Boolean).slice(0, 2).map((w) => w[0]).join('').toUpperCase()
  const dirty = name.trim() !== me.fullName || email.trim() !== (me.email ?? '')
  const etype = me.employmentType

  return (
    <section className="card mx-auto max-w-xl overflow-hidden">
      <div className="flex flex-col items-center bg-gradient-to-br from-brand-700 via-brand-600 to-[#1F2B50] px-6 pb-6 pt-8 text-center text-white">
        <span className="flex h-20 w-20 items-center justify-center rounded-full bg-white text-2xl font-semibold text-brand-700 shadow-lg ring-4 ring-white/30">{initials}</span>
        <h1 className="mt-3 text-xl font-semibold">{me.fullName}</h1>
        <p className="text-sm text-white/70">{me.code}</p>
      </div>

      <form className="space-y-4 p-5" onSubmit={(e) => { e.preventDefault(); setSaved(false); save.mutate() }}>
        <Field label="Name"><input className="input" required maxLength={150} value={name} onChange={(e) => { setName(e.target.value); setSaved(false) }} /></Field>
        <Field label="Email"><input type="email" className="input" autoComplete="email" value={email} onChange={(e) => { setEmail(e.target.value); setSaved(false) }} /></Field>

        {/* Set by an admin: shown, not editable */}
        <div className="grid gap-4 rounded-xl bg-slate-50 p-3.5 text-sm sm:grid-cols-2 dark:bg-slate-800/40">
          <ReadOnly k="Employee ID" v={me.code} />
          <ReadOnly k="Position" v={me.position || <span className="text-slate-400">Not set</span>} />
          <ReadOnly k="Account type" v={me.role} />
          <ReadOnly k="Employee type" v={etype ? <Badge tone={EMPLOYMENT_TONE[etype]}>{etype}</Badge> : <span className="text-slate-400">Not set</span>} />
        </div>

        {save.error && <p className="alert-error" role="alert">{(save.error as ApiError).message}</p>}
        <div className="flex items-center gap-3">
          <button className="btn-primary px-6" disabled={save.isPending || !dirty}>{save.isPending ? <Spinner /> : <Save className="h-4 w-4" />} {save.isPending ? 'Saving…' : 'Save'}</button>
          {saved && !dirty && <span className="inline-flex items-center gap-1 text-sm text-emerald-600" role="status"><Check className="h-4 w-4" /> Saved</span>}
          <Link to="/account/password" className="btn-secondary ml-auto"><KeyRound className="h-4 w-4" /> Change password</Link>
        </div>
      </form>
    </section>
  )
}

function ReadOnly({ k, v }: { k: string; v: React.ReactNode }) {
  return (
    <div>
      <p className="mb-1 flex items-center gap-1 text-xs text-slate-500"><Lock className="h-3 w-3" />{k}</p>
      <p className="font-medium text-slate-900 dark:text-white">{v}</p>
    </div>
  )
}
