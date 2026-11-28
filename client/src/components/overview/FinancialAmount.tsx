import { isNegative, money } from './overviewText'

export function FinancialAmount({ value, className, tone }: { value: string | null; className: string; tone?: 'income' }) {
  const color = isNegative(value) ? ' ov-negative' : value !== null && tone === 'income' ? ' ov-positive' : ''
  return <p className={`${className}${color}`} data-unavailable={value === null || undefined}>
    {value === null ? 'Indisponível' : money(value)}
  </p>
}
