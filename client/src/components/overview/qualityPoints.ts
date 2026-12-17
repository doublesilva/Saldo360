import type { DashboardOverview } from '../../api/overview'
import type { PlanActualDashboard } from '../../api/planActual'
import { explain } from './overviewText'

/** Nome de cada bloco de qualidade do servidor, na linguagem da tela. */
const blockLabels: Record<string, string> = {
  accounts: 'Saldos das contas', commitments: 'Agenda', cardPayments: 'Faturas dos cartões', goals: 'Metas', budget: 'Orçamento', recent: 'Lançamentos',
  classification: 'Classificação', transfers: 'Transferências', cashFlow: 'Fluxo de caixa', reconciliation: 'Conciliação com o banco', monthlyResult: 'Resultado do mês',
  balanceBridge: 'Ponte entre o saldo de hoje e o fechamento',
}
/** Motivos genéricos de cobertura dos blocos (os específicos vêm de `explain`). */
const blockReasons: Record<string, string> = {
  ReconciliationCoverage: 'O saldo do banco e o saldo calculado pelos lançamentos ainda não foram conciliados.',
  OpeningBalanceUnavailable: 'Falta saldo inicial em pelo menos uma conta.', CashFlowIdentityMismatch: 'O saldo inicial e os movimentos não explicam o fechamento calculado.',
  TransferSnapshotMismatch: 'As leituras das transferências divergem entre si.', BankDataUnavailable: 'O banco ainda não informou os dados necessários para conciliar.',
  BankDifferenceExplainedByPending: 'A diferença é um débito que o banco já descontou do saldo, mas ainda mostra como pendente.',
  AccountsNotComparable: 'Parte das contas ainda não pode ser comparada com o banco: há movimentações aguardando decisão ou histórico incompleto.',
  NoBankPosition: 'Há conta sem saldo informado pelo banco.',
}

export interface QualityPoint { key: string; label: string; state: 'Partial' | 'Unavailable'; reasons: string[] }

/** Pontos parciais da Visão Geral (blocos de qualidade do servidor), com os motivos já em texto; o resultado do mês leva também os motivos de cobertura do plano. */
export function qualityPoints(quality: DashboardOverview['quality'] | undefined, plan: PlanActualDashboard | null): QualityPoint[] {
  if (!quality) return []
  return Object.entries(quality.blocks).filter(([, block]) => block && block.state !== 'Complete').map(([key, block]) => {
    const codes = key === 'monthlyResult' ? [...block.reasons, ...(plan?.coverage.reasons ?? [])] : block.reasons
    const texts = [...new Set(codes.flatMap(code => blockReasons[code] ? [blockReasons[code]] : explain([code])))]
    return { key, label: blockLabels[key] ?? key, state: block.state as QualityPoint['state'], reasons: texts }
  })
}

