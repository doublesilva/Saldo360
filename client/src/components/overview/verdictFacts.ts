import type { FinancialDecision } from '../../api/overview'
import { caveat } from './decisionText'
import { recoveryPendingText } from './overviewText'

// O que o "Hoje" do celular e a "Situação do mês" do computador dizem igual sobre o veredito do servidor.

export const verdictTone: Record<string, string> = { Covered: 'ov-positive', CoveredWithCredit: 'ov-warning', Insufficient: 'ov-negative', Unavailable: '' }

export const sentence = (text: string | null) => text ? text.charAt(0).toUpperCase() + text.slice(1) : null

/** Motivo curto de a disponibilidade segura não ter valor: o código do servidor, na linguagem da tela. */
const marginReasons: Record<string, string> = {
  ConsolidatedScope: 'Calculada por conta: escolha uma conta para ver.',
  CompetenceNotCurrent: 'Calculada só para o mês atual.',
  OpeningBalanceMissing: 'Falta o saldo inicial da conta.',
  BalanceUnavailable: 'O saldo projetado não pôde ser calculado.',
}
export function availabilityReason(decision: FinancialDecision): string {
  const code = decision.safeMargin.reasons[0]
  // Sem meta de recuperação: pendente (o servidor ainda não pôde calculá-la, e diz por quê) não é o mesmo que nunca registrada.
  if (code === 'RecoveryTargetUnavailable') {
    const recovery = decision.recovery
    if (recovery.state === 'Pending' && recovery.reason === 'CardCoverageIncomplete') return 'Algumas faturas ainda são estimadas ou aguardam fechamento.'
    if (recovery.state === 'Pending') return `A meta de recuperação do cheque especial ainda não pôde ser calculada: ${(recovery.reason && recoveryPendingText[recovery.reason]) || 'faltam dados'}.`
    return recovery.state === 'NotRegistered' ? 'Falta registrar a meta de recuperação do cheque especial.' : 'A meta de recuperação do cheque especial não está disponível.'
  }
  if (code) return marginReasons[code] ?? caveat(code)
  return 'Exige o saldo de hoje conferido com o banco.'
}
