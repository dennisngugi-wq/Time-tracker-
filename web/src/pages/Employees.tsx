import { useState } from 'react'
import { Link } from 'react-router-dom'
import { keepPreviousData, useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { Lock, Pencil, Tags, Unlock, Upload, UserPlus } from 'lucide-react'
import { api, EMPLOYMENT_TONE, EMPLOYMENT_TYPES, ROLES, type CreatedEmployee, type Employee, type EmployeeUpsert, type EmploymentType, type Paged, type Role } from '../api/client'
import { ImportPanel } from '../components/ImportPanel'
import { useLookups } from '../components/pickers'
import { Badge, Confirm, ErrorState, Field, IconButton, Modal, Spinner, useToast } from '../components/ui'
import { Pager, Panel, PmpTable, SearchPanel, useLiveSearch } from '../components/pmp'
import { exportPdf } from '../lib/pdf'
import { useAuth } from '../lib/auth'
import { firstName } from '../lib/format'
import { PdfIcon, ExcelIcon } from '../components/FileIcons'
import { Combobox } from '../components/Combobox'

type EditForm = Omit<EmployeeUpsert, 'employmentType'> & { id?: number; employmentType: EmploymentType | null }
const blank: EditForm = { code: '', fullName: '', email: '', department: '', position: '', role: 'Employee', supervisorId: null, timeZone: null, nightShift: false, employmentType: null }
/** Where DDD teams work. "Automatic" = taken from the person's browser / laptop when they sign in. */
const ZONES: [string, string][] = [
  ['Africa/Nairobi', 'Nairobi, Kenya (UTC+3)'], ['Africa/Kampala', 'Kampala, Uganda (UTC+3)'], ['Africa/Addis_Ababa', 'Addis Ababa, Ethiopia (UTC+3)'],
  ['Africa/Dar_es_Salaam', 'Dar es Salaam, Tanzania (UTC+3)'], ['Africa/Kigali', 'Kigali, Rwanda (UTC+2)'], ['Africa/Johannesburg', 'South Africa (UTC+2)'],
  ['Africa/Lagos', 'Lagos, Nigeria (UTC+1)'], ['Africa/Accra', 'Accra, Ghana (UTC+0)'],
  ['Asia/Phnom_Penh', 'Phnom Penh, Cambodia (UTC+7)'], ['Asia/Vientiane', 'Vientiane, Laos (UTC+7)'], ['Asia/Bangkok', 'Bangkok, Thailand (UTC+7)'],
  ['Asia/Ho_Chi_Minh', 'Ho Chi Minh, Vietnam (UTC+7)'], ['Asia/Jakarta', 'Jakarta, Indonesia (UTC+7)'], ['Asia/Manila', 'Manila, Philippines (UTC+8)'],
  ['Asia/Kolkata', 'India (UTC+5:30)'], ['Asia/Dhaka', 'Dhaka, Bangladesh (UTC+6)'], ['Asia/Colombo', 'Colombo, Sri Lanka (UTC+5:30)'], ['Asia/Karachi', 'Karachi, Pakistan (UTC+5)'],
  ['Europe/London', 'London, UK'], ['America/New_York', 'New York, USA'], ['UTC', 'UTC'],
]

export default function EmployeesPage() {
  const { me, can } = useAuth()
  const isAdmin = can('ManageEmployees')
  const qc = useQueryClient()
  const toast = useToast()
  const { data: lookups } = useLookups()
  const [q, setQ] = useState('')
  const [role, setRole] = useState('')
  const [dept, setDept] = useState('')
  const [active, setActive] = useState('')
  const [etype, setEtype] = useState('')
  const [bulk, setBulk] = useState<{ codes: string; type: EmploymentType; others: EmploymentType | '' } | null>(null)
  const [page, setPage] = useState(1)
  const [edit, setEdit] = useState<EditForm | null>(null)
  const [lockTarget, setLockTarget] = useState<Employee | null>(null)
  const [importing, setImporting] = useState(false)

  const params = { q, role, department: dept, active, employmentType: etype, page, pageSize: 25 }
  const { data, isLoading, error } = useQuery({ queryKey: ['employees', params], queryFn: () => api.get<Paged<Employee>>('/api/employees', params), placeholderData: keepPreviousData })
  const supervisors = useQuery({ queryKey: ['supervisors'], queryFn: () => api.get<Paged<Employee>>('/api/employees', { pageSize: 200, active: true, role: 'Supervisor' }), enabled: isAdmin })
  const admins = useQuery({ queryKey: ['admins'], queryFn: () => api.get<Paged<Employee>>('/api/employees', { pageSize: 200, active: true, role: 'Admin' }), enabled: isAdmin })
  const supOptions = [...(supervisors.data?.items ?? []), ...(admins.data?.items ?? [])].sort((a, b) => a.fullName.localeCompare(b.fullName))

  const refresh = () => { qc.invalidateQueries({ queryKey: ['employees'] }); qc.invalidateQueries({ queryKey: ['lookups'] }); qc.invalidateQueries({ queryKey: ['supervisors'] }) }
  const save = useMutation({
    mutationFn: async (): Promise<Employee | CreatedEmployee> => {
      const { id, ...body } = edit!
      return id ? api.put<Employee>(`/api/employees/${id}`, body) : api.post<CreatedEmployee>('/api/employees', body)
    },
    onSuccess: (r) => {
      refresh()
      toast.success(r && 'temporaryPassword' in r ? `Employee added. Default password: ${r.temporaryPassword}` : 'Employee saved')
      setEdit(null)
    },
    onError: toast.error,
  })
  const lock = useMutation({
    mutationFn: (e: Employee) => api.post(`/api/employees/${e.id}/lock`, { locked: e.isActive }),
    onSuccess: (_, e) => { toast.success(e.isActive ? `${firstName(e.fullName)} locked` : `${firstName(e.fullName)} unlocked`); setLockTarget(null); refresh() },
    onError: toast.error,
  })
  const setTypes = useMutation({
    mutationFn: () => api.post<{ updated: number; othersUpdated: number; unknownCodes: string[] }>('/api/employees/employment-type', {
      codes: bulk!.codes.split(/[\s,;]+/).filter(Boolean), type: bulk!.type, othersType: bulk!.others || null,
    }),
    onSuccess: (r) => {
      toast.success(`${r.updated} set to ${bulk!.type}${bulk!.others ? `, ${r.othersUpdated} set to ${bulk!.others}` : ''}`,
        r.unknownCodes.length ? [`Not found: ${r.unknownCodes.join(', ')}`] : [])
      setBulk(null); refresh(); qc.invalidateQueries({ queryKey: ['assignments'] })
    },
    onError: toast.error,
  })
  const canManage = (e: Employee) => isAdmin || e.id !== me?.id

  const [draft, setDraft] = useState({ code: '', name: '', role: '', dept: '', active: '', etype: '' })
  const doSearch = () => { setQ(draft.code || draft.name); setRole(draft.role); setDept(draft.dept); setActive(draft.active); setEtype(draft.etype); setPage(1) }
  useLiveSearch(draft, doSearch, ['code', 'name'])
  const pdf = async () => {
    try {
      const all = await api.get<Paged<Employee>>('/api/employees', { q, role, department: dept, active, employmentType: etype, page: 1, pageSize: 200 })
      let items = all.items
      for (let p = 2; p <= Math.min(10, Math.ceil(all.total / 200)); p++) items = items.concat((await api.get<Paged<Employee>>('/api/employees', { q, role, department: dept, active, employmentType: etype, page: p, pageSize: 200 })).items)
      await exportPdf({ title: 'Employees', fileName: 'employees.pdf', subtitle: q ? `Search "${q}"` : 'All employees', landscape: false,
        headers: ['Employee ID', 'Employee Name', 'Department', 'Role', 'Type', 'Supervisor', 'Status'],
        rows: items.map((e) => [e.code, e.fullName, e.department, e.role, e.employmentType, e.supervisorName, e.isActive ? 'Active' : 'Locked']) })
    } catch (e) { toast.error(e) }
  }

  return (
    <>
      <SearchPanel onSubmit={doSearch}
        buttons={<>
          <button type="button" className="btn-secondary" onClick={() => { setDraft({ code: '', name: '', role: '', dept: '', active: '', etype: '' }); setQ(''); setRole(''); setDept(''); setActive(''); setEtype(''); setPage(1) }}>Reset</button>
        </>}
        exports={<>
          <button type="button" className="btn-secondary" onClick={() => api.download('/api/employees', { q, role, department: dept, active, employmentType: etype }, 'xlsx')}><ExcelIcon /> Excel</button>
          <button type="button" className="btn-secondary" onClick={pdf}><PdfIcon /> PDF</button>
        </>}>
        <Field label="Employee Id"><input className="input" placeholder="e.g. NBO2041" value={draft.code} onChange={(e) => setDraft({ ...draft, code: e.target.value })} /></Field>
        <Field label="Employee Name"><input className="input" placeholder="Given or family name" value={draft.name} onChange={(e) => setDraft({ ...draft, name: e.target.value })} /></Field>
        <Field label="Role"><select className="input" value={draft.role} onChange={(e) => setDraft({ ...draft, role: e.target.value })}><option value="">All roles</option>{ROLES.map((r) => <option key={r}>{r}</option>)}</select></Field>
        <Field label="Type"><select className="input" value={draft.etype} onChange={(e) => setDraft({ ...draft, etype: e.target.value })}><option value="">All types</option>{EMPLOYMENT_TYPES.map((t) => <option key={t}>{t}</option>)}<option value="none">Not set</option></select></Field>
        <Field label="Status"><select className="input" value={draft.active} onChange={(e) => setDraft({ ...draft, active: e.target.value })}><option value="">Any status</option><option value="true">Active</option><option value="false">Locked</option></select></Field>
      </SearchPanel>

      <Panel title="Manage Employee" pad={false} actions={isAdmin && <>
        <button className="btn-secondary" onClick={() => setBulk({ codes: '', type: 'FTE', others: '' })}><Tags className="h-4 w-4" /> Set employee type</button>
        <button className="btn-secondary" onClick={() => setImporting(true)}><Upload className="h-4 w-4" /> Import from HRIS</button>
        <button className="btn-primary" onClick={() => setEdit({ ...blank })}><UserPlus className="h-4 w-4" /> Add Employee</button>
      </>}>
        {error ? <ErrorState error={error} /> : (
          <>
            <Pager page={page} pageSize={25} total={data?.total ?? 0} onPage={setPage} />
            <PmpTable<Employee> loading={isLoading} rows={data?.items ?? []} rowKey={(e) => e.id} cols={[
              { key: 'c', header: 'Employee ID', card: 'sub', render: (e) => <span className="tabular-nums">{e.code}</span> },
              { key: 'n', header: 'Employee Name', card: 'title', render: (e) => <span className="font-medium text-slate-900 dark:text-white">{e.fullName}</span> },
              { key: 'd', header: 'Department', render: (e) => e.department ?? '—' },
              { key: 't', header: 'Type', render: (e) => e.employmentType ? <Badge tone={EMPLOYMENT_TONE[e.employmentType]}>{e.employmentType}</Badge> : <span className="text-slate-400">—</span> },
              { key: 'r', header: 'Role', render: (e) => <Badge tone={e.role === 'Admin' ? 'violet' : e.role === 'Supervisor' ? 'blue' : 'slate'}>{e.role}</Badge> },
              { key: 's', header: 'Supervisor', render: (e) => e.supervisorName ?? '—' },
              { key: 'l', header: 'Locked', align: 'center', render: (e) => canManage(e)
                ? <button className={`inline-flex items-center gap-1 rounded-md px-2 py-1 text-xs font-semibold ${e.isActive ? 'text-emerald-700 hover:bg-emerald-50' : 'text-accent hover:bg-red-50'}`} title={e.isActive ? 'Click to lock' : 'Click to unlock'} onClick={() => setLockTarget(e)}>
                    {e.isActive ? <><Unlock className="h-4 w-4" /> Unlocked</> : <><Lock className="h-4 w-4" /> Locked</>}</button>
                : (e.isActive ? 'Unlocked' : 'Locked') },
              { key: 'a', header: '', align: 'right', render: (e) => canManage(e) && (
                <div className="flex items-center justify-end gap-3">
                  {can('ManageRights') && e.id !== me?.id && <Link to={`/employee/${e.id}/rights`} className="text-xs font-semibold text-brand-600 dark:text-sky-400 hover:underline">Rights</Link>}
                  {can('ManageEmployees') && <Link to={`/employee/${e.id}/change-password`} className="text-xs font-semibold text-brand-600 dark:text-sky-400 hover:underline">Change password</Link>}
                  {isAdmin && <IconButton icon={Pencil} tone="brand" label="Edit" onClick={() => setEdit({ id: e.id, code: e.code, fullName: e.fullName, email: e.email, department: e.department, position: e.position, role: e.role, supervisorId: e.supervisorId, timeZone: e.timeZone ?? null, nightShift: e.nightShift, employmentType: e.employmentType })} />}
                </div>) },
            ]} />
            {(data?.total ?? 0) > 0 && <Pager page={page} pageSize={25} total={data!.total} onPage={setPage} bottom />}
          </>
        )}
      </Panel>

      <Modal open={!!edit} onClose={() => setEdit(null)} title={edit?.id ? 'Edit employee' : 'Add employee'} wide footer={<>
        <button className="btn-secondary" onClick={() => setEdit(null)}>Cancel</button>
        <button className="btn-primary" disabled={!edit?.code || !edit?.fullName || save.isPending} onClick={() => save.mutate()}>{save.isPending && <Spinner />} Save</button>
      </>}>
        {edit && (
          <div className="grid gap-4 sm:grid-cols-2">
            <Field label="Employee ID *" hint="Must be unique, e.g. NBO2041"><input className="input uppercase" value={edit.code} onChange={(e) => setEdit({ ...edit, code: e.target.value })} /></Field>
            <Field label="Full name *"><input className="input" value={edit.fullName} onChange={(e) => setEdit({ ...edit, fullName: e.target.value })} /></Field>
            <Field label="Email"><input type="email" className="input" value={edit.email ?? ''} onChange={(e) => setEdit({ ...edit, email: e.target.value })} /></Field>
            <Field label="Department"><input className="input" list="depts" value={edit.department ?? ''} onChange={(e) => setEdit({ ...edit, department: e.target.value })} /><datalist id="depts">{lookups?.departments.map((d) => <option key={d} value={d} />)}</datalist></Field>
            <Field label="Position"><input className="input" value={edit.position ?? ''} onChange={(e) => setEdit({ ...edit, position: e.target.value })} /></Field>
            <Field label="Role" hint={can('ManageRights') ? 'Use Rights for detailed rights and project access.' : 'Only people with "Manage rights" can change roles.'}><select className="input" disabled={!can('ManageRights')} value={edit.role} onChange={(e) => setEdit({ ...edit, role: e.target.value as Role })}>{ROLES.map((r) => <option key={r}>{r}</option>)}</select></Field>
            <Field label="Type"><select className="input" disabled={edit.role !== 'Employee'} title={edit.role !== 'Employee' ? 'Admins and supervisors are always FTE' : undefined} value={edit.role !== 'Employee' ? 'FTE' : edit.employmentType ?? ''} onChange={(e) => setEdit({ ...edit, employmentType: (e.target.value || null) as EmploymentType | null })}><option value="" disabled={!!edit.id && !!edit.employmentType}>Not set</option>{EMPLOYMENT_TYPES.map((t) => <option key={t}>{t}</option>)}</select></Field>
            <Field label="Time zone" className="sm:col-span-2" hint="Used for their 'today', the midnight reset and future-date checks. Automatic = from their browser or laptop at sign-in.">
              <select className="input" value={edit.timeZone ?? ''} onChange={(e) => setEdit({ ...edit, timeZone: e.target.value })}>
                <option value="">Automatic (from their browser / laptop)</option>
                {edit.timeZone && !ZONES.some(([z]) => z === edit.timeZone) && <option value={edit.timeZone}>{edit.timeZone}</option>}
                {ZONES.map(([z, l]) => <option key={z} value={z}>{l}</option>)}
              </select>
            </Field>
            <Field label="Shift" className="sm:col-span-2" hint="Night shift: the shift runs past midnight and is one PRS entry, dated the night it started.">
              <select className="input" value={edit.nightShift ? 'night' : 'day'} onChange={(e) => setEdit({ ...edit, nightShift: e.target.value === 'night' })}>
                <option value="day">Day shift</option><option value="night">Night shift</option>
              </select>
            </Field>
            <Field label="Supervisor" className="sm:col-span-2"><Combobox allowClear placeholder="No supervisor (type a name or ID to search)" value={edit.supervisorId ?? ''}
              options={supOptions.filter((s) => s.id !== edit.id).map((s) => ({ value: s.id, label: s.fullName, hint: s.code }))}
              onChange={(v) => setEdit({ ...edit, supervisorId: v === '' ? null : Number(v) })} /></Field>
            {!edit.id && <p className="text-xs text-slate-500 sm:col-span-2">A temporary password is generated. The employee must change it at first sign-in.</p>}
          </div>
        )}
      </Modal>

      <Confirm open={!!lockTarget} title={lockTarget?.isActive ? 'Lock account?' : 'Unlock account?'} confirmLabel={lockTarget?.isActive ? 'Lock account' : 'Unlock account'} danger={lockTarget?.isActive} busy={lock.isPending}
        message={lockTarget && (lockTarget.isActive ? <>{lockTarget.fullName} ({lockTarget.code}) will be signed out and cannot sign in until unlocked. Their entries are kept.</> : <>{lockTarget.fullName} will be able to sign in again.</>)}
        onConfirm={() => lockTarget && lock.mutate(lockTarget)} onClose={() => setLockTarget(null)} />
      <Modal open={!!bulk} onClose={() => setBulk(null)} title="Set employee type" footer={<>
        <button className="btn-secondary" onClick={() => setBulk(null)}>Cancel</button>
        <button className="btn-primary" disabled={!bulk?.codes.trim() || setTypes.isPending} onClick={() => setTypes.mutate()}>{setTypes.isPending && <Spinner />} Save</button>
      </>}>
        {bulk && (
          <div className="space-y-4">
            <Field label="Employee IDs" hint="Paste from Excel: one per line, or separated by commas or spaces.">
              <textarea className="input min-h-[140px] font-mono text-xs" placeholder={'NBO2041\nNBO0013'} value={bulk.codes} onChange={(e) => setBulk({ ...bulk, codes: e.target.value })} />
            </Field>
            <Field label="These people are"><select className="input" value={bulk.type} onChange={(e) => setBulk({ ...bulk, type: e.target.value as EmploymentType })}>{EMPLOYMENT_TYPES.map((t) => <option key={t}>{t}</option>)}</select></Field>
            <Field label="Everyone else is"><select className="input" value={bulk.others} onChange={(e) => setBulk({ ...bulk, others: e.target.value as EmploymentType | '' })}>
              <option value="">Leave as they are</option>{EMPLOYMENT_TYPES.filter((t) => t !== bulk.type).map((t) => <option key={t}>{t}</option>)}</select></Field>
          </div>
        )}
      </Modal>
      <Modal open={importing} onClose={() => setImporting(false)} title="Import employees from HRIS" wide>
        <ImportPanel url="/api/employees/import" templateName="employees-template.csv" table="employees" onDone={() => { refresh(); }} columns={[
          { name: 'code', required: true, example: 'NBO9999', note: 'Unique Employee ID; duplicates are reported' },
          { name: 'full_name', required: true, example: 'Jane Example' },
          { name: 'email', example: 'jane@example.com' },
          { name: 'department', example: 'Data Services' },
          { name: 'position', example: 'Data Associate' },
          { name: 'role', example: 'Employee', note: 'Employee, Supervisor or Admin' },
          { name: 'employment_type', example: 'Consultant', note: 'FTE, Consultant or Contractor (may be empty)' },
          { name: 'supervisor_code', example: 'NBO2041', note: "Supervisor's Employee ID" },
        ]} />
      </Modal>
    </>
  )
}
