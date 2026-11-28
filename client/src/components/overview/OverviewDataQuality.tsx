import type { DashboardOverview } from '../../api/overview'

const reasons: Record<string, string> = {
  NoAccountsInScope: 'O recorte não tem contas para calcular o caixa.',
  OpeningBalanceUnavailable: 'Falta saldo inicial em pelo menos uma conta.',
  CashFlowIdentityMismatch: 'O saldo inicial e os movimentos não explicam o fechamento calculado.',
  TransferSnapshotMismatch: 'As leituras das transferências divergem entre si.',
  CashFlowCoverage: 'Os dados de caixa estão incompletos.',
  BankDataUnavailable: 'O banco ainda não informou os dados necessários para conciliar.',
}

export function OverviewDataQuality({ quality }: { quality?: DashboardOverview['quality'] }) {
  if (!quality) return null
  const blocks = [
    { label: 'Fluxo de caixa', block: quality.blocks.cashFlow },
    { label: 'Conciliação', block: quality.blocks.reconciliation },
  ].filter(({ block }) => block && block.state !== 'Complete')
  if (blocks.length === 0) return null

  return <section className="ov-card ov-quality" aria-labelledby="ov-quality-title">
    <h3 id="ov-quality-title">Qualidade dos dados</h3>
    <ul>{blocks.map(({ label, block }) => {
      const explained = block.reasons.flatMap(reason => reasons[reason] ? [reasons[reason]] : [])
      return <li key={label}>
        <strong>{label}</strong>{' '}
        <span className="ov-tag ov-tag--warning">{block.state === 'Partial' ? 'Parcial' : 'Indisponível'}</span>
        <p className="ov-meta">{explained.length > 0 ? explained.join(' ') : 'A cobertura disponível limita a conferência deste recorte.'}</p>
      </li>
    })}</ul>
  </section>
}
