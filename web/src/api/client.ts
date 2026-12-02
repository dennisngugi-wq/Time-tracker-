// Types are generated from the .NET API (npm run gen:api) so the UI always matches the server.
import type { components } from './schema'

type S = components['schemas']
export type Role = S['Role']
export type UnitType = string // admins can add their own unit types (Projects page), so the API sends/accepts plain text, not a closed enum
export type EmploymentType = S['EmploymentType']
export const EMPLOYMENT_TYPES: EmploymentType[] = ['FTE', 'Consultant', 'Contractor']
export const EMPLOYMENT_TONE = { FTE: 'slate', Consultant: 'violet', Contractor: 'amber' } as const
export type EntryStatus = S['EntryStatus']
export type Me = S['MeDto']
export type PasswordRequest = { id: number; employeeId: number; code: string; fullName: string; email: string | null; message: string; createdUtc: string; status: string; handledBy: string | null; handledUtc: string | null }
export type Employee = S['EmployeeDto']
export type EmployeeUpsert = S['EmployeeUpsert']
export type CreatedEmployee = S['CreatedEmployeeDto']
export type Project = S['ProjectDto']
export type ProjectDetail = S['ProjectDetailDto']
export type ProjectUpsert = S['ProjectUpsert']
export type Task = S['TaskDto']
export type TaskUpsert = S['TaskUpsert']
export type Assignment = S['AssignmentDto']
export type AssignRequest = S['AssignRequest']
export type Lookups = S['LookupsDto']
export type LookupProject = S['LookupProject']
export type LookupEmployee = S['LookupEmployee']
export type Entry = S['EntryDto']
export type EntryUpsert = S['EntryUpsert']
export type EntryList = S['EntryListDto']
export type EntrySaveResult = S['EntrySaveResult']
export type ReportRow = S['ReportRow']
export type Dashboard = S['DashboardDto']
export type ImportResult = S['ImportResult']
export type Audit = S['AuditDto']
export type Permission = S['Permission']
export type Rights = S['RightsDto']
export type RightsUpdate = S['RightsUpdate']
export type Paged<T> = { items: T[]; total: number; page: number; pageSize: number }

/** Built-in unit types; the Projects page also offers any an admin has added (GET /api/projects/unit-types). */
export const UNIT_TYPES: UnitType[] = ['Hour', 'FTE', 'Record', 'Image', 'Page', 'Kchar', 'Book', 'Frame', 'Link', 'Other']
export const ROLES: Role[] = ['Employee', 'Supervisor', 'Admin']

export class ApiError extends Error {
  constructor(public status: number, message: string, public errors: string[] = []) {
    super(message)
  }
}

type Query = Record<string, string | number | boolean | null | undefined>

export function qs(params: Query = {}) {
  const p = new URLSearchParams()
  for (const [k, v] of Object.entries(params)) if (v !== undefined && v !== null && v !== '') p.set(k, String(v))
  const s = p.toString()
  return s ? `?${s}` : ''
}

async function request<T>(method: string, url: string, body?: unknown): Promise<T> {
  // Tell the server where this person is, so "today" and midnight follow their own time zone (Nairobi, Phnom Penh, ...).
  const init: RequestInit = { method, credentials: 'same-origin', headers: { 'X-Time-Zone': Intl.DateTimeFormat().resolvedOptions().timeZone } }
  if (body instanceof FormData) init.body = body
  else if (body !== undefined) {
    init.body = JSON.stringify(body)
    ;(init.headers as Record<string, string>)['Content-Type'] = 'application/json'
  }
  let res: Response
  try { res = await fetch(url, init) } catch {
    throw new ApiError(0, 'Cannot reach the PRS server right now. Please try again in a moment.')
  }
  if (res.status === 204) return undefined as T
  const text = await res.text()
  const data = text ? safeJson(text) : undefined
  if (!res.ok) {
    const d = (data ?? {}) as { message?: string; detail?: string; title?: string; errors?: unknown }
    const errors = Array.isArray(d.errors) ? (d.errors as string[]) : []
    let msg = d.message ?? d.detail ?? d.title ?? (res.status === 403 ? 'You do not have access to this.' : `Request failed (${res.status})`)
    // 500/502/503/504 with no message from our API = the server is down or restarting (the dev proxy answers instead).
    if (res.status >= 500 && !d.message && !d.detail) msg = 'Cannot reach the PRS server right now. Please try again in a moment.'
    // Session expired / not signed in: say so plainly and go back to the login page (except while logging in).
    if (res.status === 401 && !url.includes('/auth/login')) {
      msg = 'Your session has expired. Please log in again.'
      window.dispatchEvent(new Event('prs:unauthorized'))
    }
    throw new ApiError(res.status, msg, errors)
  }
  return data as T
}

function safeJson(t: string) {
  try { return JSON.parse(t) } catch { return t }
}

export const api = {
  get: <T>(url: string, params?: Query) => request<T>('GET', url + qs(params)),
  post: <T>(url: string, body?: unknown) => request<T>('POST', url, body),
  put: <T>(url: string, body?: unknown) => request<T>('PUT', url, body),
  del: <T>(url: string) => request<T>('DELETE', url),
  /** Download a sample import file (Excel, SQL or CSV) built from the screen's columns. */
  async sample(format: 'xlsx' | 'sql' | 'csv', table: string, columns: { name: string; example: string }[], stem: string) {
    const res = await fetch('/api/import/sample', {
      method: 'POST', credentials: 'same-origin',
      headers: { 'Content-Type': 'application/json', 'X-Time-Zone': Intl.DateTimeFormat().resolvedOptions().timeZone },
      body: JSON.stringify({ format, table, fileName: stem, columns }),
    })
    if (!res.ok) throw new ApiError(res.status, 'Could not create the sample file. Please try again.')
    const a = document.createElement('a')
    a.href = URL.createObjectURL(await res.blob()); a.download = `${stem}.${format}`; a.click()
    setTimeout(() => URL.revokeObjectURL(a.href), 10_000)
  },
  /** Download a CSV/XLSX export through the browser (keeps the session cookie). */
  download(url: string, params: Query, format: 'csv' | 'xlsx') {
    const a = document.createElement('a')
    a.href = url + qs({ ...params, format })
    a.rel = 'noopener'
    document.body.appendChild(a)
    a.click()
    a.remove()
  },
}
