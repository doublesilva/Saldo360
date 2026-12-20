import { Component, Suspense, type ReactNode } from 'react'
import { OperationalError, OperationalLoading } from './OperationalFeedback'

/** Área da tela aberta: aviso enquanto o arquivo dela chega e erro com saída se não chegar, sem derrubar o menu. Use com `key` da tela, para o erro de uma não ficar na outra. */
export class ScreenBoundary extends Component<{ children: ReactNode }, { failed: boolean }> {
  state = { failed: false }
  static getDerivedStateFromError() { return { failed: true } }
  render() {
    if (this.state.failed) return <section className="card"><OperationalError error="Não foi possível abrir esta tela. Recarregue a página para tentar de novo." onRetry={() => window.location.reload()} retryLabel="Recarregar a página" /></section>
    return <Suspense fallback={<section className="card"><OperationalLoading>Abrindo a tela…</OperationalLoading></section>}>{this.props.children}</Suspense>
  }
}
