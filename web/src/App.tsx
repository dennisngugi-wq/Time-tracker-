import { Navigate, Route, Routes } from 'react-router-dom'
import Layout from './components/Layout'
import { Loading } from './components/ui'
import { useAuth } from './lib/auth'
import AssignmentsPage from './pages/Assignments'
import AccountProfilePage from "./pages/Profile"
import { AccountPasswordPage, ChangePasswordPage, EmployeePasswordPage, LoginPage } from "./pages/Auth"
import DashboardPage from './pages/Dashboard'
import EmployeesPage from './pages/Employees'
import EntriesPage, { ApprovalsPage } from './pages/Entries'
import EntryEditor from './pages/EntryEditor'
import EntryDetailPage from './pages/EntryDetail'
import { AuditPage } from './pages/Misc'
import ProjectsPage, { ProjectDetailPage } from './pages/Projects'
import ReportsPage from './pages/Reports'
import RightsPage from './pages/Rights'
import AdminPanelPage from './pages/AdminPanel'
import TodayPage from './pages/Today'
import AttendancePage from './pages/Attendance'
import ActivityDayPage from './pages/ActivityDay'

export default function App() {
  const { me, loading, can } = useAuth()
  if (loading) return <div className="flex min-h-screen items-center justify-center"><Loading /></div>
  if (!me) return <LoginPage />
  if (me.mustChangePassword) return <ChangePasswordPage forced />

  const need = (ok: boolean, el: JSX.Element) => (ok ? el : <Navigate to="/productivity-entries" replace />)
  return (
    <Routes>
      <Route element={<Layout />}>
        <Route index element={can('ViewReports') ? <DashboardPage /> : <Navigate to="/productivity-entries" replace />} />
        <Route path="productivity/today" element={need(can('ViewTeamToday'), <TodayPage />)} />
        <Route path="productivity/attendance" element={<AttendancePage />} />
        <Route path="productivity/activity/:employeeId/:date" element={<ActivityDayPage />} />
        <Route path="productivity-entries" element={<EntriesPage />} />
        <Route path="productivity-entries/create" element={need(can('CreateForOthers') || (me.allowSelfEntry && can('CreateProductivity')), <EntryEditor />)} />
        <Route path="productivity-entries/:id" element={<EntryDetailPage />} />
        <Route path="productivity-entries/:id/update" element={need(me.role === 'Admin', <EntryEditor />)} />
        <Route path="productivity-entries/approvals" element={need(can('ApproveProductivity'), <ApprovalsPage />)} />
        <Route path="reports" element={need(can('ViewReports'), <ReportsPage />)} />
        <Route path="employee" element={need(can('ManageEmployees') || can('ManageRights'), <EmployeesPage />)} />
        <Route path="employee/assign" element={need(can('AssignProjects'), <AssignmentsPage />)} />
        <Route path="admin/panel" element={need(me.role === 'Admin', <AdminPanelPage />)} />
        <Route path="employee/:id/rights" element={need(can('ManageRights'), <RightsPage />)} />
        <Route path="employee/:id/change-password" element={need(can('ManageEmployees'), <EmployeePasswordPage />)} />
        <Route path="projects" element={need(can('ManageProjects') || can('AssignProjects'), <ProjectsPage />)} />
        <Route path="projects/:id" element={need(can('ManageProjects') || can('AssignProjects'), <ProjectDetailPage />)} />
        <Route path="audit" element={need(can('ViewAuditLog'), <AuditPage />)} />
        <Route path="account/password" element={<AccountPasswordPage />} />
        <Route path="account/profile" element={<AccountProfilePage />} />
        <Route path="*" element={<Navigate to="/" replace />} />
      </Route>
    </Routes>
  )
}
