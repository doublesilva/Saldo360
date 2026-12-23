import type { FinancialDecision, OverviewEssentials, OverviewIncomeCommitment } from '../../api/overview'
import { unavailableReason } from './decisionText'
import { availabilityReason } from './verdictFacts'
import { recoveryPendingText } from './overviewText'

// FINUX-13: cada dimensão da Saúde financeira tem valor ou o motivo de não ter. Os códigos são do servidor; aqui só a tradução.

const notRead = 'Os dados desta parte não puderam ser lidos agora.'

export const liquidityReason = (decision: FinancialDecision | null) => decision ? availabilityReason(decision) : notRead

export const balanceReason = (decision: FinancialDecision | null) =>
  decision ? unavailableReason(decision.coverage.unavailableReason) ?? 'Faltam dados para projetar o saldo.' : notRead

const overdraftReasons: Record<string, string> = {
  ConsolidatedScope: 'Calculado por conta: escolha uma conta para ver.',
  AccountDidNotOpenNegative: 'A conta não começou o mês no cheque especial.',
}
export function overdraftReason(decision: FinancialDecision | null): string {
  if (!decision) return notRead
  const { reason } = decision.recovery
  if (reason && overdraftReasons[reason]) return overdraftReasons[reason]
  return `O fechamento ainda não pôde ser calculado: ${(reason && recoveryPendingText[reason]) || 'faltam dados'}.`
}

const essentialReasons: Record<string, string> = {
  NoEssentialCategories: 'Marque em Categorias quais despesas são essenciais.',
  InsufficientHistory: 'São necessários três meses fechados com gastos registrados.',
  NoEssentialSpending: 'As categorias essenciais não tiveram gastos nos últimos três meses fechados.',
  NoEmergencyFund: 'Falta um objetivo ativo de reserva de emergência.',
}
export function essentialReason(essentials: OverviewEssentials | null | undefined): string {
  const code = essentials?.reasons.find(reason => essentialReasons[reason])
  return code ? essentialReasons[code] : notRead
}

const commitmentReasons: Record<string, string> = {
  InsufficientHistory: 'São necessários três meses fechados com receitas registradas.',
  NoRecurringIncome: 'Nenhuma receita se repetiu em cada um dos três meses fechados.',
}
export function commitmentReason(commitment: OverviewIncomeCommitment | null | undefined): string {
  const code = commitment?.reasons.find(reason => commitmentReasons[reason])
  return code ? commitmentReasons[code] : notRead
}

const commitmentCaveats: Record<string, string> = {
  VariableIncome: 'A renda variou muito nesses meses: o percentual pode mudar bastante.',
  UnassignedCommitments: 'Há parcelas sem conta de pagamento definida: elas ficaram fora desta conta.',
  CardInstallmentsIncomplete: 'Algumas parcelas de cartão ainda não podem ser previstas: o percentual pode ser maior.',
}
export const commitmentCaveatsOf = (commitment: OverviewIncomeCommitment) => commitment.reasons.flatMap(reason => commitmentCaveats[reason] ?? [])
