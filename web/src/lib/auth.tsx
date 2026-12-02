import { createContext, useContext, useEffect, type ReactNode } from 'react'
import { useQuery, useQueryClient } from '@tanstack/react-query'
import { api, ApiError, type Me, type Permission } from '../api/client'

type AuthState = {
  me: Me | null
  loading: boolean
  isSupervisor: boolean
  isAdmin: boolean
  /** True when the signed-in person holds this right (the server enforces the same rule). */
  can: (p: Permission) => boolean
  setMe: (me: Me | null) => void
  logout: () => Promise<void>
}

const Ctx = createContext<AuthState | null>(null)

export function AuthProvider({ children }: { children: ReactNode }) {
  const qc = useQueryClient()
  const { data, isLoading } = useQuery({
    queryKey: ['me'],
    queryFn: async () => {
      try { return await api.get<Me>('/api/auth/me') } catch (e) {
        if (e instanceof ApiError && (e.status === 401 || e.status === 403)) return null
        throw e
      }
    },
    staleTime: 5 * 60_000,
    retry: false,
  })

  useEffect(() => {
    const onUnauth = () => qc.setQueryData<Me | null>(['me'], null)
    window.addEventListener('prs:unauthorized', onUnauth)
    return () => window.removeEventListener('prs:unauthorized', onUnauth)
  }, [qc])

  const me = data ?? null
  const value: AuthState = {
    me,
    loading: isLoading,
    // "supervisor-like" = can act on other people's productivity
    isSupervisor: !!me && (me.role === 'Admin' || ['CreateForOthers', 'ApproveProductivity', 'ViewTeamToday'].some((p) => me.permissions.includes(p as Permission))),
    isAdmin: me?.role === 'Admin',
    can: (p) => !!me && (me.role === 'Admin' || me.permissions.includes(p)),
    setMe: (m) => qc.setQueryData<Me | null>(['me'], m),
    logout: async () => {
      try { await api.post('/api/auth/logout') } catch { /* already signed out */ }
      // Show the login page first, then forget everything else this person loaded.
      // (qc.clear() would also drop the "me" query the screen is watching, so it kept showing the old user.)
      await qc.cancelQueries()
      qc.setQueryData<Me | null>(['me'], null)
      qc.removeQueries({ predicate: (q) => q.queryKey[0] !== 'me' })
      window.history.replaceState(null, '', '/')
    },
  }
  return <Ctx.Provider value={value}>{children}</Ctx.Provider>
}

export function useAuth() {
  const v = useContext(Ctx)
  if (!v) throw new Error('useAuth outside AuthProvider')
  return v
}
