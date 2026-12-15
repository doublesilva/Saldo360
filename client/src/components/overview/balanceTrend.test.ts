import { describe, expect, it } from 'vitest'
import type { FinancialCalendarBalanceKind, FinancialCalendarBalanceResponse } from '../../api/financialCalendar'
import { balanceTrend, nearestPoint } from './balanceTrend'

type Row = [date: string, kind: FinancialCalendarBalanceKind, closing: string, position: number]
const balance = (rows: Row[], minimum: string | null): FinancialCalendarBalanceResponse => ({
  from: rows[0][0], through: rows[rows.length - 1][0], accountId: 'a', openingBalance: '0.00', unavailableReason: null,
  days: rows.map(([date, kind, closingBalance, chartPosition]) => ({ date, kind, income: '0.00', expense: '0.00', transferIn: '0.00', transferOut: '0.00', closingBalance, chartPosition, hasOverduePending: false, isNegative: closingBalance.startsWith('-'), unavailableReason: null })),
  risk: { minimumProjectedBalance: minimum, firstNegativeProjectedDate: null, endingProjectedBalance: null },
})
const label = (trend: ReturnType<typeof balanceTrend>) => trend?.labels.map(item => `${item.kind} ${item.point.day.date}`)

describe('evolução diária do saldo', () => {
  it('liga o projetado ao último dia realizado e rotula hoje, o menor saldo e o primeiro dia; o fechamento igual ao menor não se repete', () => {
    const trend = balanceTrend(balance([['2026-12-01', 'Realized', '-13061.97', 1000], ['2026-12-14', 'Realized', '-9000.00', 67], ['2026-12-15', 'Projected', '-8706.57', 0], ['2026-12-24', 'Projected', '-11361.88', 610], ['2026-12-31', 'Projected', '-11361.88', 610]], '-11361.88'), '2026-12-15')!
    expect(trend.projected[0]).toBe(trend.realized[trend.realized.length - 1])
    expect(label(trend)).toEqual(['today 2026-12-15', 'minimum 2026-12-24', 'first 2026-12-01'])
    expect(trend.belowFrom).toBe(0) // o mês inteiro abaixo de zero
  })

  it('a linha do zero fica na proporção entre o maior e o menor saldo; sem dia negativo não há faixa', () => {
    expect(balanceTrend(balance([['2026-12-01', 'Realized', '300.00', 0], ['2026-12-02', 'Realized', '-100.00', 1000]], null), '2027-01-01')!.belowFrom).toBe(75)
    expect(balanceTrend(balance([['2026-12-01', 'Realized', '300.00', 0], ['2026-12-02', 'Realized', '100.00', 1000]], null), '2027-01-01')!.belowFrom).toBeNull()
  })

  it('rótulos do mesmo lado que colidiriam cedem ao mais importante; a dica usa o dia mais próximo', () => {
    const rows = Array.from({ length: 11 }, (_, index): Row => [`2026-12-${String(index + 1).padStart(2, '0')}`, index < 9 ? 'Realized' : 'Projected', `${500 + index}.00`, 1000 - index * 100])
    const trend = balanceTrend(balance(rows, '509.00'), '2026-12-10')!
    expect(label(trend)).toEqual(['today 2026-12-10', 'first 2026-12-01'])
    expect(nearestPoint(trend.points, 34).day.date).toBe('2026-12-04')
  })
})
