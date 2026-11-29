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

export function financialPosition(assets: bigint, liabilities: bigint, essentials: bigint | null, reserve: bigint | null, independentIncome: bigint | null, targetMonths: number | null) {
  if (essentials !== null && essentials <= 0n) throw new Error('Informe despesas essenciais positivas.')
  if (targetMonths !== null && (!Number.isInteger(targetMonths) || targetMonths < 1 || targetMonths > 36)) throw new Error('Informe uma meta de 1 a 36 meses.')
  const target = essentials === null || targetMonths === null ? null : essentials * BigInt(targetMonths)
  return {
    net: assets - liabilities,
    target,
    reserveMonths: reserve === null || essentials === null ? null : decimalText(reserve * 100n / essentials),
    reserveGap: reserve === null || target === null ? null : reserve >= target ? 0n : target - reserve,
    independentCoverage: independentIncome === null || essentials === null ? null : decimalText(independentIncome * 10000n / essentials),
    independentGap: independentIncome === null || essentials === null ? null : independentIncome >= essentials ? 0n : essentials - independentIncome,
  }
}
