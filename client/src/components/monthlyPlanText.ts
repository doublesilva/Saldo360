import type { CoverageState, PlanHistoryEntry, PlanLineKind, PlanLineNature, RiskLevel } from '../api/monthlyPlan'
import { formatBrlDecimal } from '../money'

/** Textos do planejamento mensal (T10.2). Só apresentação: nenhum número é calculado aqui. */
export const money = (value: string | null) => value === null ? 'Indisponível' : formatBrlDecimal(value)
export const plannedMoney = (value: string | null) => value === null ? 'Não definido' : formatBrlDecimal(value)
export const errorText = (error: unknown) => error instanceof Error ? error.message : 'Falha inesperada.'

export const kindLabels: Record<PlanLineKind, string> = { Income: 'Receita', Expense: 'Despesa', Transfer: 'Transferência' }
export const natureLabels: Record<PlanLineNature, string> = { Recurring: 'Recorrente', Fixed: 'Fixa', Variable: 'Variável', Extraordinary: 'Extraordinária', Reserve: 'Reserva / provisão' }
export const riskLabels: Record<RiskLevel, string> = { High: 'Alto', Medium: 'Médio', Unknown: 'Indefinido', Low: 'Baixo' }
export const periodLabels = { Past: 'Mês encerrado', Current: 'Mês corrente', Future: 'Mês futuro' } as const
export const actionLabels: Record<PlanHistoryEntry['action'], string> = { Created: 'Criada', Revised: 'Revisada', Removed: 'Removida', Restored: 'Restaurada', Copied: 'Copiada' }
/** Rótulos dos estados de cobertura: os mesmos no veredito da Visão Geral e nos seis meses. */
export const coverageLabels: Record<CoverageState, string> = { Covered: 'Compromissos cobertos', CoveredWithCredit: 'Depende de crédito', Insufficient: 'Insuficiência projetada', Unavailable: 'Dados insuficientes' }

export const pendencyText: Record<string, string> = {
  NoPlan: 'Este mês ainda não tem planejamento. Adicione receitas e despesas, ou copie o mês anterior.',
  MovementsInReview: 'Há movimentações aguardando sua decisão: elas ainda não entram nos totais realizados.',
  ItemizedAboveLimit: 'Há categorias em que as linhas detalhadas somam mais que a meta do Orçamento.',
  HourlyIncomeAboveCalendar: 'Há receitas por hora com mais dias faturáveis que os dias de segunda a sexta do mês, sem os que você cadastrou.',
  LineOnInactiveAccount: 'Há linhas em conta inativa. Elas continuam no histórico, mas não aceitam novas linhas.',
}

export const riskReasonText: Record<string, string> = {
  UsesOverdraft: 'O saldo fica negativo, mas cabe no limite do cheque especial.',
  BeyondOverdraftLimit: 'O saldo passa do limite do cheque especial.',
  OverdraftLimitNotInformed: 'O saldo fica negativo e a conta não tem limite cadastrado: cadastre o limite em Configurações para saber se ele cobre.',
  CategoryLimitExceeded: 'Meta de categoria excedida.',
  ProjectedExpenseAbovePlan: 'Despesa projetada acima da planejada.',
  ResultBelowPlan: 'Resultado projetado abaixo do planejado.',
  BalanceUnavailable: 'Saldo projetado indisponível.',
  IncompleteCoverage: 'Cobertura incompleta: parte das obrigações ainda é estimativa.',
}

export const incomeSourceLabels: Record<string, string> = {
  Forecast: 'Estimativa aprovada', Realized: 'Realizada (substitui a estimativa)', Dismissed: 'Descartada', NotConfigured: 'Sem previsão aprovada', None: 'Sem recebimento no mês',
}
export const overdraftStateLabels: Record<string, string> = { Fixed: 'Meta fixada', Provisional: 'Meta provisória (calculada, não gravada)', None: 'Sem uso do limite na abertura' }

export const sourceText: Record<string, string> = { MonthlyPlan: 'Planejamento mensal', PlannedTransactions: 'Previsões cadastradas', Budget: 'Soma das metas por categoria', AggregateTarget: 'Meta total do Orçamento' }

export const dateTime = (iso: string) => `${iso.slice(8, 10)}/${iso.slice(5, 7)}/${iso.slice(0, 4)} ${new Date(iso).toLocaleTimeString('pt-BR', { hour: '2-digit', minute: '2-digit', timeZone: 'America/Sao_Paulo' })}`
