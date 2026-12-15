import type { FinancialCalendarMonthlyProjectionMonth } from '../../api/financialCalendar'

/** Meses projetados para responder "quando saio do cheque especial?" (a mesma projeção mensal da Agenda, pelo servidor). */
export const OVERDRAFT_OUTLOOK_MONTHS = 12

type Month = FinancialCalendarMonthlyProjectionMonth
export interface OverdraftOutlook { exit: Month | null; deepest: Month & { minimumProjectedBalance: string } }

/** Escolhe o mês de saída e o de maior uso entre os meses do servidor. Nulo quando nenhum mês fica negativo ou falta saldo projetado. */
export function overdraftOutlook(months: Month[]): OverdraftOutlook | null {
  const known = months.filter((m): m is Month & { minimumProjectedBalance: string } => m.minimumProjectedBalance !== null && m.unavailableReason === null)
  if (known.length !== months.length || known.length === 0) return null
  const negative = known.filter(m => m.minimumProjectedBalance.startsWith('-'))
  if (negative.length === 0) return null
  const deepest = negative.reduce((a, b) => (compareAmounts(b.minimumProjectedBalance, a.minimumProjectedBalance) < 0 ? b : a))
  const lastNegative = negative[negative.length - 1]
  const exit = known.find(m => m.month > lastNegative.month) ?? null
  return { exit, deepest }
}

/** Compara valores decimais em texto sem converter o dinheiro para cálculo (só ordenação). */
function compareAmounts(a: string, b: string): number { return Number(a) - Number(b) }
