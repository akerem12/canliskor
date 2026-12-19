import { Component } from 'react'
import type { ErrorInfo, ReactNode } from 'react'
import { en } from '../i18n/en'
import type { Dictionary } from '../i18n/en'
import { AlertTriangleIcon } from './Icons'

interface Props {
  children: ReactNode
  t?: Dictionary
  onReset?: () => void
}

interface State {
  hasError: boolean
}

/** Catches unexpected render errors so one malformed response never turns the whole app into a blank screen. */
export class ErrorBoundary extends Component<Props, State> {
  state: State = { hasError: false }

  static getDerivedStateFromError(): State {
    return { hasError: true }
  }

  componentDidCatch(_error: Error, _info: ErrorInfo) {
    // Error is already captured by getDerivedStateFromError; keep console clean in tests.
  }

  private handleReset = () => {
    this.setState({ hasError: false })
    if (this.props.onReset) {
      this.props.onReset()
    } else {
      window.location.reload()
    }
  }

  render() {
    if (!this.state.hasError) return this.props.children

    const t = this.props.t ?? en
    return (
      <main className="page" role="alert">
        <div className="panel">
          <div className="empty">
            <span className="empty__icon" aria-hidden><AlertTriangleIcon size={28} /></span>
            <p className="empty__title">{t.common.errorTitle}</p>
            <p className="empty__hint">{t.common.errorHint}</p>
            <button className="empty__retry" onClick={this.handleReset}>
              {this.props.onReset ? t.common.tryAgain : t.common.reload}
            </button>
          </div>
        </div>
      </main>
    )
  }
}
