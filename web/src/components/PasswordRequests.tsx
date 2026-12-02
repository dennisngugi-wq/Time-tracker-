import { useState } from 'react'
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { Check, KeyRound, Mail, Wand2, X } from 'lucide-react'
import { api, type PasswordRequest } from '../api/client'
import { Field, Modal, Spinner, useToast } from './ui'

const ago = (iso: string) => {
  const m = Math.round((Date.now() - new Date(iso.endsWith('Z') ? iso : iso + 'Z').getTime()) / 60000)
  return m < 1 ? 'Just now' : m < 60 ? `${m} min ago` : m < 1440 ? `${Math.round(m / 60)} h ago` : `${Math.round(m / 1440)} d ago`
}
// Easy to read out over a call and to type: a short word and four digits, like Lion4829.
const WORDS = ['Lion', 'Star', 'Moon', 'Rain', 'Blue', 'Gold', 'Tree', 'Bird', 'Wind', 'Rock', 'Sand', 'Lake', 'Fish', 'Sun', 'Hill']
const suggest = () => {
  const r = crypto.getRandomValues(new Uint32Array(2))
  return `${WORDS[r[0] % WORDS.length]}${1000 + (r[1] % 9000)}`
}

/** Admins: "forgot password" requests from the login page. Set a new password for the person, or dismiss. */
export function PasswordRequests() {
  const qc = useQueryClient()
  const toast = useToast()
  const [target, setTarget] = useState<PasswordRequest | null>(null)
  const [pw, setPw] = useState('')
  const list = useQuery({ queryKey: ['pw-requests'], queryFn: () => api.get<PasswordRequest[]>('/api/password-requests', { status: 'open' }), refetchInterval: 60_000 })
  const refresh = () => ['pw-requests', 'pw-requests-count'].forEach((k) => qc.invalidateQueries({ queryKey: [k] }))
  const reset = useMutation({
    mutationFn: () => api.post(`/api/password-requests/${target!.id}/reset`, { newPassword: pw }),
    onSuccess: () => { toast.success(`New password set for ${target!.fullName}`, ['Tell them the password. They choose their own at the next sign-in.']); setTarget(null); setPw(''); refresh() },
    onError: toast.error,
  })
  const dismiss = useMutation({ mutationFn: (id: number) => api.post(`/api/password-requests/${id}/dismiss`), onSuccess: refresh, onError: toast.error })
  const rows = list.data ?? []
  if (!rows.length) return null

  return (
    <section className="card overflow-hidden border-amber-300 ring-1 ring-amber-200 dark:ring-amber-900/50">
      <header className="flex items-center gap-2 border-b border-amber-200 bg-amber-50 px-4 py-2.5 dark:border-amber-900/50 dark:bg-amber-950/30">
        <KeyRound className="h-4 w-4 text-amber-700" />
        <h2 className="text-sm font-semibold text-amber-900 dark:text-amber-200">Password reset requests</h2>
        <span className="rounded-full bg-accent px-2 py-px text-[11px] font-semibold text-white">{rows.length}</span>
      </header>
      <ul className="divide-y divide-slate-100 dark:divide-slate-800">
        {rows.map((r) => (
          <li key={r.id} className="flex flex-wrap items-start gap-3 px-4 py-3">
            <div className="min-w-0 flex-1">
              <p className="text-sm font-semibold text-slate-900 dark:text-white">{r.fullName} <span className="font-normal text-slate-500">· {r.code}</span></p>
              {r.email && <p className="flex items-center gap-1 text-xs text-slate-500"><Mail className="h-3 w-3" />{r.email}</p>}
              <p className="mt-1 whitespace-pre-wrap text-sm text-slate-700 dark:text-slate-300">“{r.message}”</p>
              <p className="mt-0.5 text-xs text-slate-400">{ago(r.createdUtc)}</p>
            </div>
            <div className="flex shrink-0 gap-2">
              <button className="btn-primary" onClick={() => { setTarget(r); setPw(suggest()) }}><KeyRound className="h-4 w-4" /> Set new password</button>
              <button className="btn-secondary" title="Close without changing the password" disabled={dismiss.isPending} onClick={() => dismiss.mutate(r.id)}>
                {dismiss.isPending && dismiss.variables === r.id ? <Spinner /> : <X className="h-4 w-4" />} Dismiss</button>
            </div>
          </li>
        ))}
      </ul>

      <Modal open={!!target} onClose={() => setTarget(null)} title={`New password · ${target?.fullName ?? ''}`}
        footer={<>
          <button className="btn-secondary" onClick={() => setTarget(null)}>Cancel</button>
          <button className="btn-primary" disabled={reset.isPending || pw.length < 4} onClick={() => reset.mutate()}>{reset.isPending ? <Spinner /> : <Check className="h-4 w-4" />} {reset.isPending ? 'Saving…' : 'Set password'}</button>
        </>}>
        <Field label="New password" hint="They must change it when they sign in.">
          <div className="flex gap-2">
            <input className="input flex-1 font-mono" value={pw} onChange={(e) => setPw(e.target.value)} autoFocus />
            <button type="button" className="btn-secondary" onClick={() => setPw(suggest())} title="Make another"><Wand2 className="h-4 w-4" /></button>
          </div>
        </Field>
      </Modal>
    </section>
  )
}
