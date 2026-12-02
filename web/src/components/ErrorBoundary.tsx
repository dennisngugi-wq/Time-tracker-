import { Component, type ErrorInfo, type ReactNode } from 'react'

/** A crash in one screen used to leave a blank white page. This shows a way out instead. */
export class ErrorBoundary extends Component<{ children: ReactNode }, { failed: boolean }> {
  state = { failed: false }
  static getDerivedStateFromError() { return { failed: true } }
  componentDidCatch(error: Error, info: ErrorInfo) { console.error('Screen crashed:', error, info.componentStack) }
  render() {
    if (!this.state.failed) return this.props.children
    return (
      <div className="flex min-h-screen items-center justify-center bg-slate-50 p-6 dark:bg-slate-950">
        <div className="card max-w-sm p-8 text-center">
          <h1 className="text-lg font-semibold text-slate-900 dark:text-white">Something went wrong</h1>
          <p className="mt-2 text-sm text-slate-500">This screen could not be shown. Your time is still being counted.</p>
          <div className="mt-6 flex gap-2">
            <button className="btn-secondary flex-1" onClick={() => this.setState({ failed: false })}>Try again</button>
            <button className="btn-primary flex-1" onClick={() => { window.location.href = '/' }}>Reload</button>
          </div>
        </div>
      </div>
    )
  }
}
