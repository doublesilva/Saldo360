import { describe, expect, it } from 'vitest'
import type { FinancialCalendarMonthlyProjectionMonth } from '../../api/financialCalendar'
import { overdraftOutlook } from './overdraftOutlook'

const month = (m: string, minimum: string | null): FinancialCalendarMonthlyProjectionMonth => ({
  month: m, realizedIncome: '0.00', realizedExpense: '0.00', pendingIncome: '0.00', pendingExpense: '0.00', overdueIncome: '0.00', overdueExpense: '0.00',
  openingBalance: '0.00', closingBalance: minimum, minimumProjectedBalance: minimum, firstNegativeProjectedDate: null, unavailableReason: minimum === null ? 'OpeningBalanceNotConfigured' : null,
} as FinancialCalendarMonthlyProjectionMonth)

describe('saída do cheque especial', () => {
  it('é o primeiro mês positivo o mês inteiro depois do último negativo; o maior uso é o menor saldo previsto', () => {
    // Produção, 15/12/2026: negativo de dez a abr (mínimo de abril −5.389,18), positivo o mês inteiro a partir de maio; maior uso em jan (−11.330,49).
    const outlook = overdraftOutlook([month('2026-12', '-10580.49'), month('2027-01', '-11330.49'), month('2027-02', '-6352.96'), month('2027-03', '-7102.96'),
      month('2027-04', '-5389.18'), month('2027-05', '598.89'), month('2027-06', '5876.95')])
    expect(outlook?.exit?.month).toBe('2027-05')
    expect(outlook?.deepest).toMatchObject({ month: '2027-01', minimumProjectedBalance: '-11330.49' })
  })

  it('um mês positivo no meio não é saída se a conta volta ao negativo depois', () => {
    const outlook = overdraftOutlook([month('2026-12', '-100.00'), month('2027-01', '50.00'), month('2027-02', '-20.00'), month('2027-03', '10.00')])
    expect(outlook?.exit?.month).toBe('2027-03')
  })

  it('os juros e o IOF estimados são o acumulado do mês da saída; sem saída, o do fim do horizonte; sem estimativa, nulo', () => {
    const charged = (m: string, minimum: string, accumulated: string) => ({ ...month(m, minimum), accumulatedOverdraftCharges: accumulated })
    const months = [charged('2026-12', '-100.00', '720.10'), charged('2027-01', '-50.00', '1550.95'), charged('2027-02', '10.00', '1951.02'), charged('2027-03', '10.00', '1956.02')]
    expect(overdraftOutlook(months)?.charges).toBe('1951.02')
    expect(overdraftOutlook(months.slice(0, 2))?.charges).toBe('1550.95')
    expect(overdraftOutlook([month('2026-12', '-100.00')])?.charges).toBeNull()
  })

  it('negativo até o fim do horizonte: sem saída; nunca negativo ou saldo indisponível: sem indicador', () => {
    expect(overdraftOutlook([month('2026-12', '-100.00'), month('2027-01', '-50.00')])?.exit).toBeNull()
    expect(overdraftOutlook([month('2026-12', '100.00'), month('2027-01', '50.00')])).toBeNull()
    expect(overdraftOutlook([month('2026-12', '-100.00'), month('2027-01', null)])).toBeNull()
  })
})
