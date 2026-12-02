import { useState } from 'react'
import { Link, useNavigate, useParams } from 'react-router-dom'
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { ArrowLeft, FolderPlus, Pencil, Plus, Trash2 } from 'lucide-react'
import { Pager, Panel, PmpTable, SearchPanel, paginate, useLiveSearch } from '../components/pmp'
import { exportPdf } from '../lib/pdf'
import { api, UNIT_TYPES, type Project, type ProjectDetail, type ProjectUpsert, type Task, type TaskUpsert } from '../api/client'
import { Badge, Confirm, ErrorState, Field, Loading, Modal, Spinner, useToast } from '../components/ui'
import { useAuth } from '../lib/auth'
import { Combobox } from '../components/Combobox'
import { PdfIcon } from '../components/FileIcons'

const blankProject: ProjectUpsert = { code: '', name: '', client: '', description: '', isInternal: false, isActive: true }

function ProjectForm({ value, onChange }: { value: ProjectUpsert; onChange: (v: ProjectUpsert) => void }) {
  const set = <K extends keyof ProjectUpsert>(k: K, v: ProjectUpsert[K]) => onChange({ ...value, [k]: v })
  return (
    <div className="grid gap-4 sm:grid-cols-3">
      <Field label="Client project code" hint="6-digit code, e.g. 103869"><input className="input" value={value.code ?? ''} onChange={(e) => set('code', e.target.value)} /></Field>
      <Field label="Project name *" className="sm:col-span-2"><input className="input" value={value.name} onChange={(e) => set('name', e.target.value)} placeholder="103869 Source Coverage Expansion, Phase 1" /></Field>
      <Field label="Client"><input className="input" value={value.client ?? ''} onChange={(e) => set('client', e.target.value)} /></Field>
      <Field label="Description" className="sm:col-span-2"><input className="input" value={value.description ?? ''} onChange={(e) => set('description', e.target.value)} /></Field>
      <label className="flex items-center gap-2 text-sm sm:col-span-3"><input type="checkbox" className="rounded border-slate-300" checked={value.isInternal} onChange={(e) => set('isInternal', e.target.checked)} /> Internal / downtime project (open to everyone, no assignment needed)</label>
      <label className="flex items-center gap-2 text-sm sm:col-span-3"><input type="checkbox" className="rounded border-slate-300" checked={value.isActive} onChange={(e) => set('isActive', e.target.checked)} /> Active (shown in the entry form)</label>
    </div>
  )
}

export default function ProjectsPage() {
  const { can } = useAuth()
  const isAdmin = can('ManageProjects')
  const qc = useQueryClient()
  const toast = useToast()
  const nav = useNavigate()
  const [q, setQ] = useState('')
  const [open, setOpen] = useState(false)
  const [form, setForm] = useState<ProjectUpsert>(blankProject)
  const { data, isLoading, error } = useQuery({ queryKey: ['projects', q], queryFn: () => api.get<Project[]>('/api/projects', { q }) })
  const create = useMutation({
    mutationFn: () => api.post<{ id: number }>('/api/projects', form),
    onSuccess: (r) => { toast.success('Project created. Now add its tasks.'); qc.invalidateQueries({ queryKey: ['projects'] }); qc.invalidateQueries({ queryKey: ['lookups'] }); nav(`/projects/${r.id}`) },
    onError: toast.error,
  })

  const [draft, setDraft] = useState({ q: '', status: '' })
  useLiveSearch(draft, () => { setQ(draft.q); setStatus(draft.status); setPage(1) }, ['q'])
  const [status, setStatus] = useState('')
  const [page, setPage] = useState(1)
  const rows = (data ?? []).filter((p) => !status || (status === 'active' ? p.isActive : status === 'inactive' ? !p.isActive : p.isInternal))
  return (
    <>
      <SearchPanel onSubmit={() => { setQ(draft.q); setStatus(draft.status); setPage(1) }}
        buttons={<>
          <button type="button" className="btn-secondary" onClick={() => { setDraft({ q: '', status: '' }); setQ(''); setStatus('') }}>Reset</button></>}
        exports={<button type="button" className="btn-secondary" disabled={!rows.length} onClick={() => exportPdf({ title: 'Projects', fileName: 'projects.pdf', landscape: false,
          headers: ['Code', 'Project Name', 'Client', 'Tasks', 'Assigned', 'Status'], rows: rows.map((p) => [p.code, p.name, p.client, p.taskCount, p.isInternal ? 'Everyone' : p.memberCount, p.isActive ? 'Active' : 'Inactive']) })}>
          <PdfIcon /> PDF</button>}>
        <Field label="Project Name / Code / Client"><input className="input" value={draft.q} onChange={(e) => setDraft({ ...draft, q: e.target.value })} placeholder="e.g. 103869 or Uber" /></Field>
        <Field label="Status"><select className="input" value={draft.status} onChange={(e) => setDraft({ ...draft, status: e.target.value })}>
          <option value="">All</option><option value="active">Active</option><option value="inactive">Inactive</option><option value="internal">Internal / downtime</option></select></Field>
      </SearchPanel>
      <Panel title="Manage Projects" subtitle="Click a project to manage its tasks, subtasks, unit types and targets." pad={false}
        actions={isAdmin && <button className="btn-primary" onClick={() => { setForm(blankProject); setOpen(true) }}><FolderPlus className="h-4 w-4" /> Create Project</button>}>
        {error ? <ErrorState error={error} /> : (
          <>
            <Pager page={page} pageSize={25} total={rows.length} onPage={setPage} />
            <PmpTable<Project> loading={isLoading} rows={paginate(rows, page, 25)} rowKey={(p) => p.id} onRowClick={(p) => nav(`/projects/${p.id}`)} cols={[
              { key: 'c', header: 'Code', card: 'hide', render: (p) => <span className="tabular-nums">{p.code ?? '—'}</span> },
              { key: 'n', header: 'Project Name', card: 'title', render: (p) => <span className="font-medium text-slate-900 dark:text-white">{p.name}</span> },
              { key: 'cl', header: 'Client', render: (p) => p.client ?? '—' },
              { key: 't', header: 'Tasks', align: 'right', render: (p) => p.taskCount },
              { key: 'm', header: 'Assigned', align: 'right', render: (p) => p.isInternal ? <Badge tone="violet">Everyone</Badge> : p.memberCount },
              { key: 's', header: 'Status', render: (p) => p.isActive ? <Badge tone="green">Active</Badge> : <Badge>Inactive</Badge> },
            ]} />
            {rows.length > 0 && <Pager page={page} pageSize={25} total={rows.length} onPage={setPage} bottom />}
          </>
        )}
      </Panel>
      <Modal open={open} onClose={() => setOpen(false)} title="New project" wide footer={<>
        <button className="btn-secondary" onClick={() => setOpen(false)}>Cancel</button>
        <button className="btn-primary" disabled={!form.name.trim() || create.isPending} onClick={() => create.mutate()}>{create.isPending && <Spinner />} Create project</button>
      </>}><ProjectForm value={form} onChange={setForm} /></Modal>
    </>
  )
}

export function ProjectDetailPage() {
  const { id } = useParams()
  const { can } = useAuth()
  const isAdmin = can('ManageProjects')
  const qc = useQueryClient()
  const toast = useToast()
  const { data, isLoading, error } = useQuery({ queryKey: ['project', id], queryFn: () => api.get<ProjectDetail>(`/api/projects/${id}`) })
  const [editProject, setEditProject] = useState<ProjectUpsert | null>(null)
  type SubTarget = { id: number; name: string; isActive: boolean; targetPerHour: number | null; saved: number | null }
  const [taskForm, setTaskForm] = useState<(TaskUpsert & { id?: number; subs?: SubTarget[] }) | null>(null)
  const [subForm, setSubForm] = useState<{ taskId: number; id?: number; name: string; isActive: boolean; targetPerHour: number | null } | null>(null)
  const unitTypes = useQuery({ queryKey: ['unit-types'], queryFn: () => api.get<string[]>('/api/projects/unit-types'), enabled: isAdmin, staleTime: 60_000 })

  const refresh = () => { qc.invalidateQueries({ queryKey: ['project', id] }); qc.invalidateQueries({ queryKey: ['projects'] }); qc.invalidateQueries({ queryKey: ['lookups'] }) }
  const saveProject = useMutation({ mutationFn: () => api.put(`/api/projects/${id}`, editProject), onSuccess: () => { toast.success('Project saved'); setEditProject(null); refresh() }, onError: toast.error })
  const saveTask = useMutation({
    mutationFn: async () => {
      const { id: tid, subs, ...body } = taskForm!
      const payload = { ...body, targetPerHour: body.targetPerHour === null || Number.isNaN(body.targetPerHour) ? null : body.targetPerHour }
      if (!tid) return api.post(`/api/projects/${id}/tasks`, payload)
      await api.put(`/api/projects/tasks/${tid}`, payload)
      // Subtask targets edited in the same dialog (only the ones that changed).
      for (const st of subs ?? []) if (st.targetPerHour !== st.saved)
        await api.put(`/api/projects/subtasks/${st.id}`, { name: st.name, isActive: st.isActive, targetPerHour: st.targetPerHour })
    },
    onSuccess: () => { toast.success(taskForm?.id ? 'Task saved' : 'Task added (with a default subtask)'); setTaskForm(null); refresh(); qc.invalidateQueries({ queryKey: ['unit-types'] }) },
    onError: toast.error,
  })
  const saveSub = useMutation({
    mutationFn: () => {
      const body = { name: subForm!.name, isActive: subForm!.id ? subForm!.isActive : true, targetPerHour: subForm!.targetPerHour }
      return subForm!.id ? api.put(`/api/projects/subtasks/${subForm!.id}`, body) : api.post(`/api/projects/tasks/${subForm!.taskId}/subtasks`, body)
    },
    onSuccess: () => { toast.success('Subtask saved'); setSubForm(null); refresh() },
    onError: toast.error,
  })

  const [delSub, setDelSub] = useState<{ id: number; name: string } | null>(null)
  const removeSub = useMutation({
    mutationFn: (sid: number) => api.del(`/api/projects/subtasks/${sid}`),
    onSuccess: () => { toast.success('Subtask deleted'); setDelSub(null); setSubForm(null); refresh() },
    onError: (e) => { setDelSub(null); toast.error(e) },
  })

  if (isLoading) return <div className="card"><Loading rows={6} /></div>
  if (error || !data) return <ErrorState error={error} />
  const p = data.project

  return (
    <>
      <Panel title={p.name} subtitle={<>{p.client ?? 'Internal'} · {p.taskCount} active tasks{!p.isInternal && ` · ${p.memberCount} assigned`}{p.description ? ` · ${p.description}` : ''}</>}
        actions={<>
          <Link to="/projects" className="btn-secondary"><ArrowLeft className="h-4 w-4" /> Manage Projects</Link>
          {!p.isInternal && <Link to="/employee/assign" className="btn-secondary">Assign employees</Link>}
          {isAdmin && <button className="btn-secondary" onClick={() => setEditProject({ code: p.code, name: p.name, client: p.client, description: p.description, isInternal: p.isInternal, isActive: p.isActive })}><Pencil className="h-4 w-4" /> Update Project</button>}
          {isAdmin && <button className="btn-primary" onClick={() => setTaskForm({ name: '', unitType: 'Record', targetPerHour: null, isActive: true })}><Plus className="h-4 w-4" /> Create Task</button>}
        </>} pad={false}>
        <PmpTable<Task> rows={data.tasks} rowKey={(t) => t.id} empty="No tasks yet. Create the tasks people work on." cols={[
          { key: 'n', header: 'Task Name', render: (t) => <span className="font-medium text-slate-900 dark:text-white">{t.name}</span> },
          { key: 'u', header: 'Unit Type', render: (t) => <Badge tone="blue">{t.unitType}</Badge> },
          { key: 'g', header: 'Target / Hour', align: 'right', render: (t) => {
            if (t.targetPerHour != null) return t.targetPerHour
            // PMP keeps targets on subtasks: show those (one value, or the range).
            const v = t.subtasks.map((st) => st.targetPerHour).filter((x): x is number => x != null)
            if (!v.length) return '—'
            const lo = Math.min(...v), hi = Math.max(...v)
            return lo === hi ? lo : `${lo}–${hi}`
          } },
          { key: 's', header: 'Subtasks', className: 'whitespace-normal', render: (t) => (
            <div className="flex flex-wrap gap-1">
              {t.subtasks.map((st) => (
                <button key={st.id} disabled={!isAdmin} onClick={() => setSubForm({ taskId: t.id, id: st.id, name: st.name, isActive: st.isActive, targetPerHour: st.targetPerHour ?? null })}
                  className={`rounded-md border px-2 py-0.5 text-xs ${st.isActive ? 'border-slate-200 bg-white dark:border-slate-700 dark:bg-slate-800' : 'border-dashed border-slate-300 text-slate-400 line-through'} ${isAdmin ? 'hover:border-brand-500' : ''}`}>
                  {st.name}{st.targetPerHour ? <span className="ml-1 text-slate-400">· {st.targetPerHour}/h</span> : null}</button>
              ))}
              {isAdmin && <button className="rounded-md border border-dashed border-slate-300 px-2 py-0.5 text-xs text-slate-500 hover:border-brand-500 hover:text-brand-600" onClick={() => setSubForm({ taskId: t.id, name: '', isActive: true, targetPerHour: null })}>+ Subtask</button>}
            </div>) },
          { key: 'st', header: 'Status', render: (t) => t.isActive ? <Badge tone="green">Active</Badge> : <Badge>Inactive</Badge> },
          { key: 'e', header: '', align: 'right', render: (t) => isAdmin && <button className="btn-ghost p-1.5" aria-label="Update task" onClick={() => setTaskForm({ id: t.id, name: t.name, unitType: t.unitType, targetPerHour: t.targetPerHour, isActive: t.isActive, subs: t.subtasks.map((st) => ({ id: st.id, name: st.name, isActive: st.isActive, targetPerHour: st.targetPerHour ?? null, saved: st.targetPerHour ?? null })) })}><Pencil className="h-4 w-4" /></button> },
        ]} />
      </Panel>

      <Modal open={!!editProject} onClose={() => setEditProject(null)} title="Edit project" wide footer={<>
        <button className="btn-secondary" onClick={() => setEditProject(null)}>Cancel</button>
        <button className="btn-primary" disabled={saveProject.isPending} onClick={() => saveProject.mutate()}>{saveProject.isPending && <Spinner />} Save</button>
      </>}>{editProject && <ProjectForm value={editProject} onChange={setEditProject} />}</Modal>

      <Modal open={!!taskForm} onClose={() => setTaskForm(null)} title={taskForm?.id ? 'Edit task' : 'Add task'} overflowVisible footer={<>
        <button className="btn-secondary" onClick={() => setTaskForm(null)}>Cancel</button>
        <button className="btn-primary" disabled={!taskForm?.name.trim() || !taskForm?.unitType.trim() || saveTask.isPending} onClick={() => saveTask.mutate()}>{saveTask.isPending && <Spinner />} Save task</button>
      </>}>
        {taskForm && (
          <div className="grid gap-4 sm:grid-cols-2">
            <Field label="Task name *" className="sm:col-span-2"><input className="input" value={taskForm.name} onChange={(e) => setTaskForm({ ...taskForm, name: e.target.value })} /></Field>
            <Field label="Unit type" hint="Pick one, or type a new one and choose Add.">
              <Combobox allowCreate value={taskForm.unitType} placeholder="Select unit type"
                options={[...new Set([...(unitTypes.data ?? UNIT_TYPES), taskForm.unitType].filter(Boolean))].map((u) => ({ value: u, label: u }))}
                onChange={(v) => setTaskForm({ ...taskForm, unitType: String(v).trim().slice(0, 20) })} />
            </Field>
            <Field label="Target per hour" hint={taskForm.subs?.length ? 'For subtasks without their own target.' : 'Leave empty if there is no target.'}><input type="number" min={0} step="any" className="input" value={taskForm.targetPerHour ?? ''} onChange={(e) => setTaskForm({ ...taskForm, targetPerHour: e.target.value === '' ? null : Number(e.target.value) })} /></Field>
            {!!taskForm.subs?.length && (
              <div className="sm:col-span-2">
                <p className="mb-1.5 text-sm font-medium text-slate-700 dark:text-slate-200">Subtask targets (per hour)</p>
                <div className="max-h-56 divide-y divide-slate-100 overflow-y-auto rounded-lg border border-slate-200 dark:divide-slate-800 dark:border-slate-700">
                  {taskForm.subs.map((st, i) => (
                    <div key={st.id} className="flex items-center gap-3 px-3 py-1.5">
                      <span className={`min-w-0 flex-1 truncate text-sm ${st.isActive ? '' : 'text-slate-400 line-through'}`} title={st.name}>{st.name}</span>
                      <input type="number" min={0} step="any" className="input w-28 py-1" aria-label={`Target for ${st.name}`} placeholder={taskForm.targetPerHour != null ? `${taskForm.targetPerHour} (task)` : 'No target'}
                        value={st.targetPerHour ?? ''} onChange={(e) => {
                          const subs = [...taskForm.subs!]
                          subs[i] = { ...st, targetPerHour: e.target.value === '' ? null : Number(e.target.value) }
                          setTaskForm({ ...taskForm, subs })
                        }} />
                    </div>
                  ))}
                </div>
              </div>
            )}
            <label className="flex items-center gap-2 text-sm sm:col-span-2"><input type="checkbox" className="rounded border-slate-300" checked={taskForm.isActive} onChange={(e) => setTaskForm({ ...taskForm, isActive: e.target.checked })} /> Active</label>
            <p className="text-xs text-slate-500 sm:col-span-2">Changing the target only affects new entries. Existing entries keep the target they were saved with.</p>
          </div>
        )}
      </Modal>

      <Modal open={!!subForm} onClose={() => setSubForm(null)} title={subForm?.id ? 'Edit subtask' : 'Add subtask'} footer={<>
        {subForm?.id && <button className="btn-secondary mr-auto text-accent" onClick={() => setDelSub({ id: subForm.id!, name: subForm.name })}><Trash2 className="h-4 w-4" /> Delete</button>}
        <button className="btn-secondary" onClick={() => setSubForm(null)}>Cancel</button>
        <button className="btn-primary" disabled={!subForm?.name.trim() || saveSub.isPending} onClick={() => saveSub.mutate()}>{saveSub.isPending && <Spinner />} Save</button>
      </>}>
        {subForm && (
          <div className="space-y-4">
            <Field label="Subtask name *"><input className="input" value={subForm.name} onChange={(e) => setSubForm({ ...subForm, name: e.target.value })} /></Field>
            <Field label="Target per hour" hint="Empty = no target. Only affects new entries."><input type="number" min={0} step="any" className="input" value={subForm.targetPerHour ?? ''} onChange={(e) => setSubForm({ ...subForm, targetPerHour: e.target.value === '' ? null : Number(e.target.value) })} /></Field>
            {subForm.id && <label className="flex items-center gap-2 text-sm"><input type="checkbox" className="rounded border-slate-300" checked={subForm.isActive} onChange={(e) => setSubForm({ ...subForm, isActive: e.target.checked })} /> Active</label>}
          </div>
        )}
      </Modal>

      <Confirm open={!!delSub} danger title="Delete subtask?" confirmLabel="Delete subtask" busy={removeSub.isPending}
        message={delSub && <><b>{delSub.name}</b> will be removed. If work was already logged on it, it is kept and you can make it inactive instead.</>}
        onConfirm={() => delSub && removeSub.mutate(delSub.id)} onClose={() => setDelSub(null)} />
    </>
  )
}
