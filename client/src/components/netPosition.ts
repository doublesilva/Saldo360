import { parseAmount } from '../money'

export function nonNegativeCents(value: string): bigint {
  const parsed = parseAmount(value)
  if (parsed.kind !== 'ok' || parsed.text.startsWith('-')) throw new Error('Informe valores não negativos, com até duas casas decimais. Use zero quando o valor for conhecido e igual a zero.')
  const [whole, fraction = ''] = parsed.text.split('.')
  return BigInt(whole) * 100n + BigInt(fraction.padEnd(2, '0'))
}

export function decimalText(cents: bigint): string {
  const amount = cents < 0n ? -cents : cents
  return `${cents < 0n ? '-' : ''}${amount / 100n}.${String(amount % 100n).padStart(2, '0')}`
}

export function financialPosition(assets: bigint, liabilities: bigint, essentials: bigint | null, independentIncome: bigint | null) {
  if (essentials !== null && essentials <= 0n) throw new Error('Informe despesas essenciais positivas.')
  return {
    net: assets - liabilities,
    independentCoverage: independentIncome === null || essentials === null ? null : decimalText(independentIncome * 10000n / essentials),
    independentGap: independentIncome === null || essentials === null ? null : independentIncome >= essentials ? 0n : essentials - independentIncome,
  }
}
