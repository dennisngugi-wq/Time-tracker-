import { createPortal } from 'react-dom'
import { createContext, useCallback, useContext, useEffect, useId, useRef, useState, type ReactNode } from 'react'
import clsx from 'clsx'
import { AlertTriangle, CheckCircle2, ChevronLeft, ChevronRight, CloudRain, Gift, Heart, Inbox, Leaf, Loader2, PartyPopper, Sun, X, XCircle } from 'lucide-react'
import { ApiError } from '../api/client'

export { clsx }

// ---------------- Toasts ----------------
type Toast = { id: number; tone: 'success' | 'error' | 'info'; title: string; lines?: string[]; leaving?: boolean; ms: number }
const ToastCtx = createContext<{ push: (t: Omit<Toast, 'id' | 'ms'>) => void }>({ push: () => {} })

/** A small seasonal touch (East-Africa friendly: no snow), changing through the year. */
function season(d = new Date()) {
  const m = d.getMonth()
  if (m === 11) return { Icon: Gift, label: 'Festive season', bar: 'from-[#AB2B2B] via-[#f2a600] to-[#008a17]' }
  if (m === 0) return { Icon: PartyPopper, label: 'New year', bar: 'from-[#f2a600] via-[#AB2B2B] to-[#2B3B6B]' }
  if (m === 1) return { Icon: Heart, label: 'February', bar: 'from-[#AB2B2B] to-[#ee7fac]' }
  if (m >= 2 && m <= 4) return { Icon: CloudRain, label: 'Long rains', bar: 'from-[#2f7fc0] to-[#00b894]' }
  if (m >= 5 && m <= 8) return { Icon: Sun, label: 'Dry season', bar: 'from-[#f2a600] to-[#f47230]' }
  return { Icon: Leaf, label: 'Short rains', bar: 'from-[#008a17] to-[#2f7fc0]' }
}

const TONE = {
  success: { Icon: CheckCircle2, ring: 'ring-emerald-500/30', iconBg: 'bg-emerald-500/15 text-emerald-600', side: 'bg-[#2B3B6B]', label: 'Done' },
  error: { Icon: XCircle, ring: 'ring-red-500/60', iconBg: 'bg-red-600 text-white', side: 'bg-red-600', label: 'Problem' },
  info: { Icon: AlertTriangle, ring: 'ring-amber-500/30', iconBg: 'bg-amber-500/15 text-amber-600', side: 'bg-[#698EA3]', label: 'Note' },
}

export function ToastProvider({ children }: { children: ReactNode }) {
  const [toasts, setToasts] = useState<Toast[]>([])
  const timers = useRef(new Map<number, { t: number; left: number; started: number }>())
  const close = useCallback((id: number) => {
    setToasts((x) => x.map((y) => (y.id === id ? { ...y, leaving: true } : y)))
    setTimeout(() => setToasts((x) => x.filter((y) => y.id !== id)), 280)
    const h = timers.current.get(id); if (h) clearTimeout(h.t); timers.current.delete(id)
  }, [])
  const arm = useCallback((id: number, ms: number) => {
    timers.current.set(id, { t: window.setTimeout(() => close(id), ms), left: ms, started: Date.now() })
  }, [close])
  const push = useCallback((t: Omit<Toast, 'id' | 'ms'>) => {
    const id = Date.now() + Math.random()
    const ms = t.tone === 'error' ? 9000 : 5000
    setToasts((x) => [...x.slice(-3), { ...t, id, ms }])
    arm(id, ms)
  }, [arm])
  const pause = (id: number) => { const h = timers.current.get(id); if (h) { clearTimeout(h.t); h.left -= Date.now() - h.started } }
  const resume = (id: number) => { const h = timers.current.get(id); if (h) arm(id, Math.max(800, h.left)) }
  const sz = season()

  return (
    <ToastCtx.Provider value={{ push }}>
      {children}
      <div className="pointer-events-none fixed inset-x-3 bottom-3 z-[80] flex flex-col items-end gap-2.5 sm:inset-x-auto sm:bottom-5 sm:right-5 sm:w-[400px]" aria-live="polite">
        {toasts.map((t) => {
          const tone = TONE[t.tone]
          return (
            <div key={t.id} role={t.tone === 'error' ? 'alert' : 'status'} onMouseEnter={() => pause(t.id)} onMouseLeave={() => resume(t.id)}
              className={clsx('toast group pointer-events-auto relative w-full overflow-hidden rounded-xl shadow-[0_12px_32px_-8px_rgba(31,43,80,.35)] ring-1', t.tone === 'error' ? 'bg-red-50 ring-2 dark:bg-red-950' : 'bg-white dark:bg-slate-900', tone.ring, t.leaving ? 'toast-out' : 'toast-in')}>
              <span className={clsx('absolute inset-y-0 left-0 w-1.5', tone.side)} />
              <div className="flex gap-3 py-3 pl-5 pr-3">
                <span className={clsx('toast-pop mt-0.5 flex h-9 w-9 shrink-0 items-center justify-center rounded-full', tone.iconBg)}><tone.Icon className="h-5 w-5" /></span>
                <div className="min-w-0 flex-1">
                  <p className={clsx('flex items-center gap-1.5 text-[11px] font-bold uppercase tracking-wider', t.tone === 'error' ? 'text-red-700 dark:text-red-300' : 'text-[#698EA3]')}>
                    DDD Productivity · {tone.label}
                    <span className="ml-auto inline-flex items-center gap-1 font-semibold normal-case tracking-normal text-slate-400" title={sz.label}><sz.Icon className="toast-sway h-3.5 w-3.5" /></span>
                  </p>
                  <p className={clsx('mt-0.5 text-sm font-semibold', t.tone === 'error' ? 'text-red-800 dark:text-red-100' : 'text-slate-900 dark:text-white')}>{t.title}</p>
                  {t.lines?.map((l, i) => <p key={i} className={clsx('mt-0.5 text-[13px]', t.tone === 'error' ? 'text-red-700 dark:text-red-200' : 'text-slate-600 dark:text-slate-300')}>{l}</p>)}
                </div>
                <button className="h-7 w-7 shrink-0 rounded-full text-slate-400 transition hover:bg-slate-100 hover:text-slate-700 dark:hover:bg-slate-800" onClick={() => close(t.id)} aria-label="Dismiss">
                  <X className="mx-auto h-4 w-4" />
                </button>
              </div>
              <span className={clsx('toast-bar absolute bottom-0 left-0 h-[3px] w-full bg-gradient-to-r group-hover:[animation-play-state:paused]', sz.bar)} style={{ animationDuration: `${t.ms}ms` }} />
            </div>
          )
        })}
      </div>
    </ToastCtx.Provider>
  )
}

export function useToast() {
  const { push } = useContext(ToastCtx)
  return {
    success: (title: string, lines?: string[]) => push({ tone: 'success', title, lines }),
    info: (title: string, lines?: string[]) => push({ tone: 'info', title, lines }),
    error: (e: unknown) => {
      if (e instanceof ApiError) push({ tone: 'error', title: e.message, lines: e.errors })
      else push({ tone: 'error', title: e instanceof Error ? e.message : 'Something went wrong' })
    },
  }
}

// ---------------- Layout bits ----------------
export function PageHeader({ title, subtitle, actions }: { title: string; subtitle?: ReactNode; actions?: ReactNode }) {
  return (
    <div className="mb-5 flex flex-col gap-3 sm:flex-row sm:items-end sm:justify-between">
      <div className="min-w-0">
        <h1 className="text-xl font-semibold tracking-tight text-slate-900 dark:text-white">{title}</h1>
        {subtitle && <p className="mt-0.5 text-sm text-slate-500 dark:text-slate-400">{subtitle}</p>}
      </div>
      {actions && <div className="flex flex-wrap gap-2">{actions}</div>}
    </div>
  )
}

export function Card({ className, children, title, actions }: { className?: string; children: ReactNode; title?: ReactNode; actions?: ReactNode }) {
  return (
    <section className={clsx('card', className)}>
      {title && (
        <header className="flex items-center justify-between gap-2 border-b border-slate-100 px-4 py-3 dark:border-slate-800">
          <h2 className="text-sm font-semibold text-slate-900 dark:text-white">{title}</h2>
          {actions}
        </header>
      )}
      {children}
    </section>
  )
}

const tones = {
  slate: 'bg-slate-100 text-slate-700 dark:bg-slate-800 dark:text-slate-300',
  green: 'bg-emerald-50 text-emerald-700 ring-emerald-600/20 dark:bg-emerald-500/10 dark:text-emerald-400',
  amber: 'bg-amber-50 text-amber-700 ring-amber-600/20 dark:bg-amber-500/10 dark:text-amber-400',
  red: 'bg-red-50 text-red-700 ring-red-600/20 dark:bg-red-500/10 dark:text-red-400',
  blue: 'bg-brand-50 text-brand-700 ring-brand-600/20 dark:bg-brand-500/10 dark:text-brand-500',
  violet: 'bg-violet-50 text-violet-700 dark:bg-violet-500/10 dark:text-violet-400',
}
export type Tone = keyof typeof tones

export function Badge({ tone = 'slate', children, className }: { tone?: Tone; children: ReactNode; className?: string }) {
  return <span className={clsx('inline-flex items-center gap-1 rounded-md px-2 py-0.5 text-xs font-medium ring-1 ring-inset ring-transparent', tones[tone], className)}>{children}</span>
}

export function StatusBadge({ status }: { status: string }) {
  // InProgress: today's running work, not ended yet (it keeps up with the current time).
  if (status === 'InProgress') return <Badge tone="blue"><span className="h-1.5 w-1.5 animate-pulse rounded-full bg-brand-600" />In progress</Badge>
  const tone: Tone = status === 'Approved' ? 'green' : status === 'Pending' ? 'amber' : 'red'
  return <Badge tone={tone}>{status}</Badge>
}

const ICON_TONES = {
  slate: 'bg-slate-500 hover:bg-slate-600',
  brand: 'bg-brand-600 hover:bg-brand-700',
  green: 'bg-emerald-600 hover:bg-emerald-700',
  amber: 'bg-amber-500 hover:bg-amber-600',
  red: 'bg-accent hover:bg-red-700',
} as const

/** A small, solid colour-filled action button for a table row (view, edit, approve, reject...) — one consistent look everywhere instead of a bare hover icon. */
export function IconButton({ icon: Icon, label, tone = 'slate', onClick, disabled, className }: {
  icon: React.ComponentType<{ className?: string }>; label: string; tone?: keyof typeof ICON_TONES
  onClick?: (e: React.MouseEvent) => void; disabled?: boolean; className?: string
}) {
  return (
    <button type="button" title={label} aria-label={label} disabled={disabled} onClick={onClick}
      className={clsx('inline-flex h-7 w-7 items-center justify-center rounded-md text-white shadow-sm transition active:scale-95 disabled:cursor-not-allowed disabled:opacity-40', ICON_TONES[tone], className)}>
      <Icon className="h-3.5 w-3.5" />
    </button>
  )
}

/** Spinning icon shown whenever something is loading or a button is busy. */
export function Spinner({ className }: { className?: string }) {
  return <Loader2 aria-hidden className={clsx('h-4 w-4 shrink-0 animate-spin', className)} />
}

/** Skeleton placeholder shaped like the content that is loading. */
export function Loading({ rows = 6, variant = 'table' }: { rows?: number; variant?: 'table' | 'cards'; label?: string }) {
  const spin = <div className="flex items-center justify-center gap-2 py-3 text-sm text-slate-500"><Spinner className="h-5 w-5 text-brand-600" /> Loading…</div>
  if (variant === 'cards') return (
    <div className="grid grid-cols-2 gap-3 lg:grid-cols-4" aria-busy="true" aria-label="Loading">
      <div className="col-span-full">{spin}</div>
      {Array.from({ length: 4 }).map((_, i) => <div key={i} className="card space-y-3 p-4"><div className="skeleton h-3 w-24" /><div className="skeleton h-7 w-20" /><div className="skeleton h-2.5 w-32" /></div>)}
    </div>
  )
  return (
    <div className="divide-y divide-slate-100 dark:divide-slate-800" aria-busy="true" aria-label="Loading">
      {spin}
      {Array.from({ length: rows }).map((_, i) => (
        <div key={i} className="flex items-center gap-4 px-4 py-3.5">
          <div className="skeleton h-3 w-20" /><div className="skeleton h-3 flex-1" style={{ maxWidth: `${40 + ((i * 17) % 35)}%` }} />
          <div className="skeleton hidden h-3 w-24 sm:block" /><div className="skeleton h-5 w-16 rounded-full" />
        </div>
      ))}
    </div>
  )
}

export function Empty({ title, hint, action }: { title: string; hint?: string; action?: ReactNode }) {
  return (
    <div className="flex flex-col items-center justify-center px-4 py-14 text-center">
      <div className="mb-3 rounded-full bg-slate-100 p-3 dark:bg-slate-800"><Inbox className="h-6 w-6 text-slate-400" /></div>
      <p className="font-medium text-slate-700 dark:text-slate-200">{title}</p>
      {hint && <p className="mt-1 max-w-sm text-sm text-slate-500">{hint}</p>}
      {action && <div className="mt-4">{action}</div>}
    </div>
  )
}

export function ErrorState({ error }: { error: unknown }) {
  return (
    <div className="alert-error m-4">
      {error instanceof Error ? error.message : 'Could not load data.'}
    </div>
  )
}

/**
 * Form field wrapper. A <div role="group"> rather than a <label>: a wrapping label sends clicks on empty
 * parts of a pop-up (calendar, dropdown) back to the first button, which closed pickers without filling them.
 */
export function Field({ label, children, hint, error, className }: { label: string; children: ReactNode; hint?: ReactNode; error?: string; className?: string }) {
  const id = useId()
  return (
    <div role="group" aria-labelledby={id} className={clsx('block', className)}>
      <span id={id} className="label">{label}</span>
      {children}
      {error ? <span className="mt-1 block text-xs text-red-600">{error}</span> : hint ? <span className="mt-1 block text-xs text-slate-500">{hint}</span> : null}
    </div>
  )
}

// ---------------- Modal & confirm ----------------
/** overflowVisible: dropdowns inside open over the modal instead of being cut off by its scroll area (short forms). */
export function Modal({ open, onClose, title, children, footer, wide, overflowVisible }: { open: boolean; onClose: () => void; title: string; children: ReactNode; footer?: ReactNode; wide?: boolean; overflowVisible?: boolean }) {
  const ref = useRef<HTMLDivElement>(null)
  const closeRef = useRef(onClose)
  closeRef.current = onClose
  // Only when it opens: the parent passes a new onClose on every render, and re-running this would move focus
  // back to the first field and snap shut any dropdown the user just opened.
  useEffect(() => {
    if (!open) return
    const prev = document.activeElement as HTMLElement | null
    const onKey = (e: KeyboardEvent) => e.key === 'Escape' && closeRef.current()
    document.addEventListener('keydown', onKey)
    const t = setTimeout(() => ref.current?.querySelector<HTMLElement>('input,select,textarea,button')?.focus(), 30)
    return () => { clearTimeout(t); document.removeEventListener('keydown', onKey); prev?.focus() }
  }, [open])
  if (!open) return null
  // Rendered at the end of the page (a portal): a form opened from the sidebar or a table always sits on top of
  // everything, never under the page's own filters.
  return createPortal(
    <div className="fixed inset-0 z-[60] flex items-end justify-center bg-slate-900/50 p-0 backdrop-blur-sm sm:items-center sm:p-4" onMouseDown={(e) => e.target === e.currentTarget && onClose()}>
      <div ref={ref} role="dialog" aria-modal="true" aria-label={title} className={clsx('card flex w-full flex-col rounded-b-none sm:rounded-xl', !overflowVisible && 'max-h-[92vh]', overflowVisible && '!overflow-visible', wide ? 'sm:max-w-3xl' : 'sm:max-w-lg')}>
        <header className="flex items-center justify-between border-b border-slate-100 px-5 py-3.5 dark:border-slate-800">
          <h2 className="font-semibold text-slate-900 dark:text-white">{title}</h2>
          <button className="btn-ghost -mr-2 p-1.5" onClick={onClose} aria-label="Close"><X className="h-4 w-4" /></button>
        </header>
        <div className={clsx('px-5 py-4', overflowVisible ? 'overflow-visible' : 'overflow-y-auto')}>{children}</div>
        {footer && <footer className="flex flex-wrap justify-end gap-2 border-t border-slate-100 px-5 py-3 dark:border-slate-800">{footer}</footer>}
      </div>
    </div>,
    document.body,
  )
}

export function Confirm({ open, title, message, confirmLabel, danger, busy, onConfirm, onClose, children }: {
  open: boolean; title: string; message: ReactNode; confirmLabel: string; danger?: boolean; busy?: boolean
  onConfirm: () => void; onClose: () => void; children?: ReactNode
}) {
  return (
    <Modal open={open} onClose={onClose} title={title} footer={<>
      <button className="btn-secondary" onClick={onClose} disabled={busy}>Cancel</button>
      <button className={danger ? 'btn-danger' : 'btn-primary'} onClick={onConfirm} disabled={busy}>{busy && <Spinner />}{confirmLabel}</button>
    </>}>
      <div className="text-sm text-slate-600 dark:text-slate-300">{message}</div>
      {children}
    </Modal>
  )
}

// ---------------- Table helpers ----------------
export function Pagination({ page, pageSize, total, onPage }: { page: number; pageSize: number; total: number; onPage: (p: number) => void }) {
  const pages = Math.max(1, Math.ceil(total / pageSize))
  const from = total === 0 ? 0 : (page - 1) * pageSize + 1
  return (
    <div className="flex items-center justify-between gap-2 border-t border-slate-100 px-4 py-2.5 text-sm text-slate-500 dark:border-slate-800">
      <span>{from.toLocaleString()}–{Math.min(page * pageSize, total).toLocaleString()} of {total.toLocaleString()}</span>
      <div className="flex items-center gap-1">
        <button className="btn-ghost p-1.5" disabled={page <= 1} onClick={() => onPage(page - 1)} aria-label="Previous page"><ChevronLeft className="h-4 w-4" /></button>
        <span className="px-1 tabular-nums">{page} / {pages}</span>
        <button className="btn-ghost p-1.5" disabled={page >= pages} onClick={() => onPage(page + 1)} aria-label="Next page"><ChevronRight className="h-4 w-4" /></button>
      </div>
    </div>
  )
}

export function PctBar({ value, threshold = 90 }: { value: number | null | undefined; threshold?: number }) {
  if (value == null) return <span className="text-slate-400">—</span>
  const color = value >= 100 ? 'bg-emerald-500' : value >= threshold ? 'bg-amber-500' : 'bg-red-500'
  return (
    <div className="flex items-center gap-2">
      <div className="h-1.5 w-16 overflow-hidden rounded-full bg-slate-200 dark:bg-slate-700">
        <div className={clsx('h-full rounded-full', color)} style={{ width: `${Math.min(value, 150) / 1.5}%` }} />
      </div>
      <span className={clsx('tabular-nums text-xs font-medium', value < threshold && 'text-red-600 dark:text-red-400')}>{Math.round(value)}%</span>
    </div>
  )
}

export function Segmented<T extends string>({ value, options, onChange }: { value: T; options: { value: T; label: string }[]; onChange: (v: T) => void }) {
  return (
    <div className="inline-flex rounded-lg border border-slate-200 bg-slate-100 p-0.5 dark:border-slate-700 dark:bg-slate-800">
      {options.map((o) => (
        <button key={o.value} onClick={() => onChange(o.value)}
          className={clsx('rounded-md px-2.5 py-1 text-xs font-medium transition', value === o.value ? 'bg-white text-slate-900 shadow-sm dark:bg-slate-950 dark:text-white' : 'text-slate-500 hover:text-slate-700 dark:hover:text-slate-300')}>
          {o.label}
        </button>
      ))}
    </div>
  )
}
