import { expect, it } from 'vitest'
import { decimalText, financialPosition, nonNegativeCents } from './netPosition'

it('preserva centavos e patrimônio negativo e cobre as despesas essenciais com a renda', () => {
  const position = financialPosition(nonNegativeCents('5.000,10'), 650005n, 100000n, 33333n)
  expect(decimalText(position.net)).toBe('-1499.95')
  expect(position.independentCoverage).toBe('33.33')
  expect(position.independentGap).toBe(66667n)
})

it('mantém renda desconhecida e rejeita despesas ou valores inválidos', () => {
  expect(financialPosition(0n, 0n, 100n, null).independentCoverage).toBeNull()
  expect(() => financialPosition(0n, 0n, 0n, 0n)).toThrow()
  expect(() => nonNegativeCents('')).toThrow()
  expect(() => nonNegativeCents('1,001')).toThrow()
})
