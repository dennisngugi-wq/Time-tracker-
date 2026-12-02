import { useState } from 'react'
import { keepPreviousData, useQuery } from '@tanstack/react-query'
import { RotateCcw } from 'lucide-react'
import { api, type Audit, type Paged } from '../api/client'
import { Pager, Panel, PmpTable, SearchPanel, useLiveSearch } from '../components/pmp'
import { Badge, ErrorState, Field, useToast, type Tone } from '../components/ui'
import { DatePicker } from '../components/DatePicker'
import { fmtDateTime } from '../lib/format'
import { exportPdf } from '../lib/pdf'
import { PdfIcon } from '../components/FileIcons'

const ACTION_TONE: Record<string, Tone> = { delete: 'red', lock: 'red', reject: 'red', create: 'green', approve: 'green', unlock: 'green', import: 'violet', import_pmp: 'violet', login: 'slate' }

export function AuditPage() {
  const toast = useToast()
  const [page, setPage] = useState(1)
  const empty = { q: '', entity: '', action: '', from: '', to: '' }
  const [draft, setDraft] = useState(empty)
  const [f, setF] = useState(draft)
  useLiveSearch(draft, () => { setF(draft); setPage(1) }, ['q'])
  const options = useQuery({ queryKey: ['audit-options'], queryFn: () => api.get<{ actions: string[]; entities: string[] }>('/api/audit/options'), staleTime: 5 * 60_000 })
  const { data, isLoading, error } = useQuery({ queryKey: ['audit', page, f], queryFn: () => api.get<Paged<Audit>>('/api/audit', { page, pageSize: 50, ...f }), placeholderData: keepPreviousData })
  const pdf = async () => {
    try {
      const all = await api.get<Paged<Audit>>('/api/audit', { page: 1, pageSize: 200, ...f })
      await exportPdf({ title: 'Audit log', fileName: 'audit-log.pdf', headers: ['When', 'Who', 'Action', 'Item', 'Details'],
        rows: all.items.map((a) => [fmtDateTime(a.at), a.actor, a.action, `${a.entity}${a.entityId ? ' #' + a.entityId : ''}`, (a.detail ?? '').slice(0, 120)]) })
    } catch (e) { toast.error(e) }
  }
  return (
    <>
      <SearchPanel onSubmit={() => { setF(draft); setPage(1) }}
        buttons={<>
          <button type="button" className="btn-secondary" onClick={() => { setDraft(empty); setF(empty); setPage(1) }}><RotateCcw className="h-4 w-4" /> Reset</button></>}
        exports={<button type="button" className="btn-secondary" onClick={pdf}><PdfIcon /> PDF</button>}>
        <Field label="Search"><input className="input" placeholder="Who, action or details" value={draft.q} onChange={(e) => setDraft({ ...draft, q: e.target.value })} /></Field>
        <Field label="Item type"><select className="input" value={draft.entity} onChange={(e) => setDraft({ ...draft, entity: e.target.value })}>
          <option value="">Everything</option>{(options.data?.entities ?? []).map((x) => <option key={x}>{x}</option>)}</select></Field>
        <Field label="Action"><select className="input" value={draft.action} onChange={(e) => setDraft({ ...draft, action: e.target.value })}>
          <option value="">All actions</option>{(options.data?.actions ?? []).map((x) => <option key={x} value={x}>{x.replaceAll('_', ' ')}</option>)}</select></Field>
        <Field label="From"><DatePicker value={draft.from} onChange={(v) => setDraft({ ...draft, from: v })} /></Field>
        <Field label="To"><DatePicker value={draft.to} onChange={(v) => setDraft({ ...draft, to: v })} /></Field>
      </SearchPanel>
      <Panel title="Audit Log" subtitle="Every change in the system: who did what, and when." pad={false}>
        {error ? <ErrorState error={error} /> : (
          <>
            <Pager page={page} pageSize={50} total={data?.total ?? 0} onPage={setPage} />
            <PmpTable<Audit> loading={isLoading} rows={data?.items ?? []} rowKey={(a) => a.id} empty="No activity yet." cols={[
              { key: 'w', header: 'When', render: (a) => <span className="tabular-nums text-slate-600 dark:text-slate-300">{fmtDateTime(a.at)}</span> },
              { key: 'u', header: 'Who', render: (a) => <span className="font-medium">{a.actor}</span> },
              { key: 'a', header: 'Action', render: (a) => <Badge tone={ACTION_TONE[a.action] ?? 'blue'}>{a.action.replaceAll('_', ' ')}</Badge> },
              { key: 'i', header: 'Item', render: (a) => `${a.entity}${a.entityId ? ` #${a.entityId}` : ''}` },
              { key: 'd', header: 'Details', render: (a) => <span className="block max-w-[460px] truncate font-mono text-xs text-slate-500" title={a.detail ?? ''}>{a.detail}</span> },
            ]} />
            {(data?.total ?? 0) > 0 && <Pager page={page} pageSize={50} total={data!.total} onPage={setPage} bottom />}
          </>
        )}
      </Panel>
    </>
  )
}

