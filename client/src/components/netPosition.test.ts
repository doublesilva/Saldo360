import { expect, it } from 'vitest'
import { decimalText, financialPosition, nonNegativeCents } from './netPosition'

it('preserva centavos, patrimônio negativo e cobre a reserva sobre despesas essenciais', () => {
  const position = financialPosition(nonNegativeCents('5.000,10'), 650005n, 100000n, 250000n, 33333n, 3)
  expect(decimalText(position.net)).toBe('-1499.95')
  expect(position.reserveMonths).toBe('2.50')
  expect(position.reserveGap).toBe(50000n)
  expect(position.independentCoverage).toBe('33.33')
  expect(position.independentGap).toBe(66667n)
})

it('mantém reserva desconhecida e rejeita despesas ou prazos inválidos', () => {
  expect(financialPosition(0n, 0n, 100n, null, 0n, 3).reserveMonths).toBeNull()
  expect(() => financialPosition(0n, 0n, 0n, 0n, 0n, 3)).toThrow()
  expect(() => nonNegativeCents('')).toThrow()
  expect(() => nonNegativeCents('1,001')).toThrow()
})
