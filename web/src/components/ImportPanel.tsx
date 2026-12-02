import { useRef, useState } from 'react'
import { useMutation } from '@tanstack/react-query'
import { CheckCircle2, FileSpreadsheet, ShieldCheck, Upload, XCircle } from 'lucide-react'
import { CsvIcon, ExcelIcon, SqlIcon } from './FileIcons'
import { api, type ImportResult } from '../api/client'
import { Pager, PmpTable, paginate } from './pmp'
import { Badge, clsx, useToast, Spinner } from './ui'

export type ImportColumn = { name: string; required?: boolean; example: string; note?: string }
type RowRes = ImportResult['rows'][number]

/** Three steps: get the template, upload the file, check it (nothing saved) then import the valid rows. */
export function ImportPanel({ url, columns, templateName, table = 'employees', onDone }: { url: string; columns: ImportColumn[]; templateName: string; table?: string; onDone?: () => void }) {
  const toast = useToast()
  const input = useRef<HTMLInputElement>(null)
  const [file, setFile] = useState<File | null>(null)
  const [drag, setDrag] = useState(false)
  const [result, setResult] = useState<ImportResult | null>(null)
  const [filter, setFilter] = useState<'all' | 'errors' | 'warnings'>('errors')
  const [page, setPage] = useState(1)
  const run = useMutation({
    mutationFn: (dryRun: boolean) => { const fd = new FormData(); fd.append('file', file!); return api.post<ImportResult>(`${url}?dryRun=${dryRun}`, fd) },
    onSuccess: (r) => {
      setResult(r); setPage(1); setFilter(r.failed ? 'errors' : 'all')
      if (!r.dryRun) { toast.success(`${r.imported} rows imported`, r.failed ? [`${r.failed} rows skipped because of errors`] : undefined); onDone?.() }
    },
    onError: toast.error,
  })
  const ok = result?.rows.filter((r) => r.ok).length ?? 0
  const [sampling, setSampling] = useState<string | null>(null)
  const sample = async (format: 'xlsx' | 'sql' | 'csv') => {
    setSampling(format)
    try { await api.sample(format, table, columns, templateName.replace(/\.\w+$/, '').replace('template', 'sample')) }
    catch (e) { toast.error(e) }
    finally { setSampling(null) }
  }
  const pick = (f: File | null | undefined) => { if (f) { setFile(f); setResult(null) } }
  const shown = (result?.rows ?? []).filter((r) => filter === 'all' || (filter === 'errors' ? !r.ok : r.warnings.length > 0))

  const [showCols, setShowCols] = useState(false)
  return (
    <div className="space-y-4">
      {/* compact steps */}
      <ol className="flex flex-wrap items-center gap-x-2 gap-y-1 text-[13px]">
        {['Get a sample', 'Choose file', 'Check', 'Import'].map((t, i) => {
          const doneStep = i === 0 ? true : i === 1 ? !!file : i === 2 ? !!result : !!result && !result.dryRun
          return (
            <li key={t} className="flex items-center gap-2">
              {i > 0 && <span className="h-px w-6 bg-slate-300" />}
              <span className={clsx('flex h-6 w-6 items-center justify-center rounded-full text-xs font-bold', doneStep ? 'bg-brand-600 text-white' : 'bg-slate-200 text-slate-500 dark:bg-slate-700')}>{i + 1}</span>
              <span className={doneStep ? 'font-semibold text-slate-800 dark:text-slate-100' : 'text-slate-500'}>{t}</span>
            </li>
          )
        })}
      </ol>

      {/* file row */}
      <div className="flex flex-col gap-3 sm:flex-row sm:items-stretch">
        <div onDragOver={(e) => { e.preventDefault(); setDrag(true) }} onDragLeave={() => setDrag(false)}
          onDrop={(e) => { e.preventDefault(); setDrag(false); pick(e.dataTransfer.files[0]) }} onClick={() => input.current?.click()}
          className={clsx('flex flex-1 cursor-pointer items-center gap-3 rounded-lg border-2 border-dashed px-4 py-3 transition',
            drag ? 'border-brand-600 bg-brand-50' : file ? 'border-emerald-500 bg-emerald-50/50 dark:bg-emerald-950/20' : 'border-slate-300 hover:border-brand-500 dark:border-slate-700')}>
          <FileSpreadsheet className={clsx('h-8 w-8 shrink-0', file ? 'text-emerald-600' : 'text-slate-400')} />
          <div className="min-w-0">
            <p className="truncate text-sm font-semibold text-slate-800 dark:text-slate-100">{file ? file.name : 'Drop an Excel, CSV or SQL file here, or click to choose'}</p>
            <p className="text-xs text-slate-500">{file ? `${(file.size / 1024).toFixed(0)} KB · click to change` : '.xlsx, .csv or .sql · up to 10 MB'}</p>
          </div>
          <input ref={input} type="file" accept=".csv,.xlsx,.sql" className="sr-only" onChange={(e) => pick(e.target.files?.[0])} />
        </div>
        <div className="flex gap-2 sm:flex-col sm:justify-center">
          <button className="btn-secondary" disabled={!file || run.isPending} onClick={() => run.mutate(true)}>{run.isPending && run.variables ? <Spinner /> : <ShieldCheck className="h-4 w-4" />} {run.isPending && run.variables ? 'Checking…' : 'Check file'}</button>
          <button className="btn-primary" disabled={!result?.dryRun || ok === 0 || run.isPending} onClick={() => run.mutate(false)}>{run.isPending && !run.variables ? <Spinner /> : <Upload className="h-4 w-4" />} {run.isPending && !run.variables ? 'Importing…' : `Import ${ok.toLocaleString()} rows`}</button>
        </div>
      </div>

      {/* columns: one line, details on request */}
      <div className="rounded-lg bg-slate-50 px-3 py-2.5 text-[13px] dark:bg-slate-800/60">
        <div className="flex flex-wrap items-center gap-1.5">
          <span className="mr-1 font-semibold text-slate-600 dark:text-slate-300">Columns:</span>
          {columns.map((c) => (
            <code key={c.name} className={clsx('rounded px-1.5 py-0.5 text-xs', c.required ? 'bg-brand-600/10 font-semibold text-brand-700 dark:text-brand-500' : 'bg-white text-slate-500 ring-1 ring-slate-200 dark:bg-slate-900 dark:ring-slate-700')}>{c.name}{c.required ? '*' : ''}</code>
          ))}
          <span className="ml-auto flex gap-3">
            <button className="font-semibold text-brand-600 dark:text-sky-400 hover:underline" onClick={() => setShowCols((v) => !v)}>{showCols ? 'Hide details' : 'Column details'}</button>
            {([['xlsx', 'Excel', ExcelIcon], ['sql', 'SQL', SqlIcon], ['csv', 'CSV', CsvIcon]] as const).map(([f, label, Icon]) => (
              <button key={f} type="button" disabled={sampling !== null} onClick={() => sample(f)} title={`Download a sample ${label} file`}
                className="inline-flex items-center gap-1 rounded-md px-1.5 py-0.5 font-semibold text-brand-600 hover:bg-white disabled:opacity-60 dark:text-sky-400 dark:hover:bg-slate-900">
                {sampling === f ? <Spinner /> : <Icon size={16} />} {label} sample</button>
            ))}
          </span>
        </div>
        {showCols && (
          <div className="mt-2.5 overflow-hidden rounded-md ring-1 ring-slate-200 dark:ring-slate-700">
            <PmpTable<ImportColumn> rows={columns} rowKey={(c) => c.name} cols={[
              { key: 'n', header: 'Column', render: (c) => <code className="text-xs font-semibold">{c.name}</code> },
              { key: 'r', header: 'Required', render: (c) => c.required ? <Badge tone="red">Required</Badge> : <span className="text-xs text-slate-400">Optional</span> },
              { key: 'e', header: 'Example', render: (c) => c.example || '—' },
              { key: 'x', header: 'Notes', className: 'whitespace-normal text-xs text-slate-500', render: (c) => c.note ?? '' },
            ]} />
          </div>
        )}
      </div>

      {result && (
        <div className="flex flex-wrap gap-2 text-[13px]">
          <span className="rounded-md bg-emerald-50 px-2.5 py-1 font-semibold text-emerald-700 dark:bg-emerald-950/30">{ok.toLocaleString()} valid</span>
          <span className="rounded-md bg-red-50 px-2.5 py-1 font-semibold text-accent dark:bg-red-950/30">{result.failed.toLocaleString()} with errors</span>
          <span className="rounded-md bg-amber-50 px-2.5 py-1 font-semibold text-amber-700 dark:bg-amber-950/30">{result.rows.filter((r) => r.warnings.length).length} warnings</span>
        </div>
      )}

      {result && (
        <div className="overflow-hidden rounded-lg border border-slate-200 dark:border-slate-700">
          <div className="flex flex-wrap items-center gap-2 border-b border-slate-100 px-4 py-2.5 dark:border-slate-800">
            <p className="flex-1 text-sm font-semibold">{result.dryRun ? 'Check result (nothing saved yet)' : `Imported ${result.imported.toLocaleString()} rows`}</p>
            {(['errors', 'warnings', 'all'] as const).map((k) => (
              <button key={k} onClick={() => { setFilter(k); setPage(1) }} className={clsx('rounded-md px-2.5 py-1 text-xs font-semibold', filter === k ? 'bg-brand-600 text-white' : 'text-slate-500 hover:bg-slate-100 dark:hover:bg-slate-800')}>
                {k === 'errors' ? 'Errors' : k === 'warnings' ? 'Warnings' : 'All rows'}</button>
            ))}
          </div>
          <Pager page={page} pageSize={25} total={shown.length} onPage={setPage} />
          <PmpTable<RowRes> rows={paginate(shown, page, 25)} rowKey={(r) => r.row} empty={filter === 'errors' ? 'No errors. Every row is valid.' : 'Nothing to show.'} cols={[
            { key: 'r', header: 'Row', render: (r) => <span className="tabular-nums">{r.row}</span> },
            { key: 's', header: 'Result', render: (r) => r.ok ? <span className="inline-flex items-center gap-1 font-semibold text-emerald-700"><CheckCircle2 className="h-4 w-4" /> OK</span> : <span className="inline-flex items-center gap-1 font-semibold text-accent"><XCircle className="h-4 w-4" /> Error</span> },
            { key: 'm', header: 'Message', className: 'whitespace-normal', render: (r) => <span className={r.ok ? 'text-amber-700' : 'text-accent'}>{r.error ?? r.warnings.join(' ') ?? ''}</span> },
          ]} />
        </div>
      )}
    </div>
  )
}
