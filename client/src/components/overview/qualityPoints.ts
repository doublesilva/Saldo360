import type { BankSource, DashboardOverview } from '../../api/overview'
import type { PlanActualDashboard } from '../../api/planActual'
import { explainReasons, withoutPlanReasons } from '../dataQualityText'
import { dateTime, dayTime } from './overviewText'

/** Nome de cada bloco de qualidade do servidor, na linguagem da tela. */
const blockLabels: Record<string, string> = {
  accounts: 'Saldos das contas', commitments: 'Agenda', cardPayments: 'Faturas dos cartões', goals: 'Objetivos', budget: 'Orçamento', recent: 'Lançamentos',
  classification: 'Classificação', transfers: 'Transferências', cashFlow: 'Fluxo de caixa', reconciliation: 'Conciliação com o banco', monthlyResult: 'Resultado do mês',
  balanceBridge: 'Ponte entre o saldo de hoje e o fechamento',
}

export interface QualityPoint { key: string; label: string; state: 'Partial' | 'Unavailable'; reasons: string[] }

/** Pontos parciais da Visão Geral (blocos de qualidade do servidor), com os motivos já em texto. O resultado do mês leva também o que limita as receitas e as
 * despesas de caixa dele. Mês encerrado não tem ponte até o fechamento: é o esperado, não um dado que falta. */
export function qualityPoints(quality: DashboardOverview['quality'] | undefined, plan: PlanActualDashboard | null): QualityPoint[] {
  if (!quality) return []
  return Object.entries(quality.blocks).filter(([, block]) => block && block.state !== 'Complete' && !block.reasons.includes('ClosedMonth')).map(([key, block]) => {
    const cash = key === 'monthlyResult' && plan ? withoutPlanReasons([...plan.income.reasons, ...plan.expenses.cashFlow.reasons]) : []
    const codes = [...block.reasons, ...cash, ...(cash.includes('CardCoverageIncomplete') ? plan!.cards.reasons.filter(code => code.startsWith('Cards:')) : [])]
    return { key, label: blockLabels[key] ?? key, state: block.state as QualityPoint['state'], reasons: explainReasons(codes) }
  })
}

/**
 * Horário do selo: o das contas do recorte exibido (a mais antiga, quando são várias), não o da conexão sincronizada por último, que pode ser de outra conta.
 * Sem a origem do recorte (servidor antigo ou recorte sem contas), usa a última sincronização concluída das conexões.
 * `short`: no celular, sem o ano, para caber em uma linha; com várias contas, "até" a sincronização mais antiga.
 */
export function syncedLabel(source: BankSource | null | undefined, latestSuccessAt: string | null | undefined, hasSync: boolean, short = false): string {
  const last = (iso: string) => short ? `Sincronizado ${dayTime(iso)}` : `Banco sincronizado ${dateTime(iso)}`
  if (source && source.accounts > 0) {
    if (source.integrated === 0) return 'Sem integração bancária'
    if (source.synced === 0 || !source.oldestSyncAt) return 'Sem sincronização com o banco'
    if (source.synced < source.integrated) return `${source.synced} de ${source.integrated} contas sincronizadas`
    if (source.synced === 1) return last(source.oldestSyncAt)
    return short ? `Sincronizado até ${dayTime(source.oldestSyncAt)}` : `Sincronização mais antiga ${dateTime(source.oldestSyncAt)}`
  }
  return latestSuccessAt ? last(latestSuccessAt) : hasSync ? 'Sem sincronização com o banco' : 'Sem integração bancária'
}
